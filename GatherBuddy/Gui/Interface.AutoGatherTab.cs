using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using GatherBuddy.AutoGather;
using GatherBuddy.AutoGather.Helpers;
using GatherBuddy.AutoGather.Lists;
using GatherBuddy.Classes;
using GatherBuddy.Crafting;
using GatherBuddy.CustomInfo;
using GatherBuddy.Interfaces;
using GatherBuddy.Plugin;
using GatherBuddy.RebornUI;
using Lumina.Text.ReadOnly;
using RebornMaterial;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using ImRaii = Dalamud.Interface.Utility.Raii.ImRaii;

namespace GatherBuddy.Gui;

public partial class Interface
{
    private class AutoGatherListsCache : IDisposable
    {
        public AutoGatherListsCache()
        {
            UpdateGatherables();
            WorldData.WorldLocationsChanged += UpdateGatherables;
            _plugin.AutoGatherListsManager.ListOrderChanged += OnListOrderChanged;
        }

        private void OnListOrderChanged()
        {
            AutoGatherListSelector.RefreshView();
        }

        public readonly AutoGatherListSelector Selector = new();

        public ReadOnlyCollection<IGatherable> AllGatherables { get; private set; }
        public ReadOnlyCollection<IGatherable> FilteredGatherables { get; private set; }
        private HashSet<IGatherable> ExcludedGatherables = [];

        public void SetExcludedGatherbales(IEnumerable<IGatherable> exclude)
        {
            var excludeSet = new HashSet<IGatherable>(exclude);
            if (!ExcludedGatherables.SetEquals(excludeSet))
            {
                var newGatherables = new List<IGatherable>(AllGatherables.Count);
                foreach (var gatherable in AllGatherables)
                {
                    if (!excludeSet.Contains(gatherable))
                    {
                        newGatherables.Add(gatherable);
                    }
                }

                UpdateGatherables(newGatherables.AsReadOnly(), excludeSet);
            }
        }

        private static ReadOnlyCollection<IGatherable> GenAllGatherables()
        {
            var all = new List<(IGatherable Item, string Name, int Index)>();
            var seenItemIds = new HashSet<uint>();
            foreach (var gatherable in GatherBuddy.GameData.Gatherables.Values)
            {
                if (HasWorldPositions(gatherable) && seenItemIds.Add(gatherable.ItemId))
                {
                    all.Add((gatherable, gatherable.Name[GatherBuddy.Language], all.Count));
                }
            }

            foreach (var fish in GatherBuddy.GameData.Fishes.Values)
            {
                if (seenItemIds.Add(fish.ItemId))
                {
                    all.Add((fish, fish.Name[GatherBuddy.Language], all.Count));
                }
            }

            all.Sort(static (lhs, rhs) =>
            {
                var order = string.Compare(lhs.Name, rhs.Name, StringComparison.CurrentCulture);
                return order != 0 ? order : lhs.Index.CompareTo(rhs.Index);
            });
            return all.ConvertAll(static entry => entry.Item).AsReadOnly();
        }

        private static bool HasWorldPositions(Gatherable gatherable)
        {
            foreach (var node in gatherable.NodeList)
            {
                foreach (var positions in node.WorldPositions.Values)
                {
                    if (positions.Count > 0)
                    {
                        return true;
                    }
                }
            }

            return false;
        }


        [MemberNotNull(nameof(FilteredGatherables)), MemberNotNull(nameof(AllGatherables))]
        private void UpdateGatherables()
            => UpdateGatherables(AllGatherables = GenAllGatherables(), []);

        [MemberNotNull(nameof(FilteredGatherables))]
        private void UpdateGatherables(ReadOnlyCollection<IGatherable> newGatherables, HashSet<IGatherable> newExcluded)
        {
            while (NewGatherableIdx > 0)
            {
                var item = FilteredGatherables![NewGatherableIdx];
                var idx = newGatherables.IndexOf(item);
                if (idx < 0)
                {
                    NewGatherableIdx--;
                }
                else
                {
                    NewGatherableIdx = idx;
                    break;
                }
            }

            FilteredGatherables = newGatherables;
            ExcludedGatherables = newExcluded;
        }

        public void Dispose()
        {
            WorldData.WorldLocationsChanged -= UpdateGatherables;
            _plugin.AutoGatherListsManager.ListOrderChanged -= OnListOrderChanged;
        }

        public int NewGatherableIdx;
        public string ItemFilter = string.Empty;
        public AutoGatherList? ItemFilterList;
        public AutoGatherList? ExcludedList;
        public int ExcludedListCount = -1;
    }

    private readonly AutoGatherListsCache _autoGatherListsCache;

    public AutoGatherList? CurrentAutoGatherList
        => _autoGatherListsCache.Selector.Selected;

    public void SelectAutoGatherList(AutoGatherList? list)
        => _autoGatherListsCache.Selector.Select(list);

    public static CraftingListDefinition? CurrentCraftingList
        => _plugin._vulcanWindow?.CurrentCraftingList;

    private static readonly M3Segment[] AutoGatherSortSegments =
    [
        new("默认", FontAwesomeIcon.ListOl, "按清单顺序显示所有物品。拖动左侧把手可调整顺序。"),
        new("按地区排序", FontAwesomeIcon.MapMarkedAlt, "将物品按地区/区域折叠分组显示。"),
        new("按刷新时间排序", FontAwesomeIcon.Clock, "按即将刷新和当前可采集的节点时间排序。"),
    ];

    private void DrawAutoGatherListsLine()
    {
        var current = _autoGatherListsCache.Selector.Selected;
        var row = new Ui.Row(M3Widgets.ButtonHeight);
        row.Place(M3Widgets.IconButtonSize);
        if (M3Widgets.IconButton("##copy", FontAwesomeIcon.Copy, "复制本自动采集清单到剪贴板", enabled: current != null))
        {
            try
            {
                ImGui.SetClipboardText(new AutoGatherList.Config(current!).ToBase64());
                Communicator.PrintClipboardMessage("自动采集列表 ", current!.Name);
            }
            catch (Exception e)
            {
                Communicator.PrintClipboardMessage("自动采集列表 ", current!.Name, e);
            }
        }

        if (Reflection.ArtisanExporter.ArtisanAssemblyEnabled)
        {
            row.Next(M3Widgets.ButtonHeight, M3.Space1);
            if (M3Widgets.Button("##artisan", "从 Artisan 导入", M3ButtonStyle.Text, FontAwesomeIcon.FileImport,
                    tooltip: "选择一份 Artisan 清单并导入为新的自动采集清单。"))
            {
                M3Menu.Open("##artisanImport");
            }

            using var menu = M3Menu.Begin("##artisanImport");
            if (menu.IsOpen)
            {
                M3Menu.Heading("导入 Artisan 清单");
                foreach (var kvp in GatherBuddy.AutoGather.ArtisanExporter.GetArtisanListNames())
                {
                    if (M3Menu.Item($"##artisan{kvp.Key}", kvp.Value, FontAwesomeIcon.ClipboardList, tooltip: $"{kvp.Value} ({kvp.Key})"))
                    {
                        Communicator.Print($"正在从 Artisan 导入 '{kvp.Value}'...");
                        GatherBuddy.AutoGather.ArtisanExporter.StartArtisanImport(kvp);
                    }
                }
            }
        }

        row.Next(M3Widgets.ButtonHeight, M3.Space1);
        if (M3Widgets.Button("##teamcraft", "从 TeamCraft 导入", M3ButtonStyle.Text, FontAwesomeIcon.Paste, enabled: current != null,
                tooltip: "将剪贴板中的 Teamcraft 清单物品添加到当前清单。"))
        {
            ImportTeamCraftList(current!);
        }

        row.Next(ImGui.GetFrameHeight(), M3.Space2);
        M3Widgets.HelpMarker(
            "关闭按地点排序时，先按启用清单的顺序，再按清单内的物品顺序采集， "
          + "但限时采集点和鱼类始终优先。\n"
          + "拖动清单可调整顺序，拖到文件夹上可将清单移入其中。\n"
          + "拖动物品左侧的把手可调整顺序，拖到另一份清单上可将物品移入该清单。\n"
          + "在采集窗口按住 Ctrl 并右键点击物品，可将其从所属清单移除。");
        row.Next(M3Widgets.IconButtonSize, M3.Space1);
        if (M3Widgets.IconButton("##discord", FontAwesomeIcon.Comments, "打开自动采集支持 Discord"))
        {
            OpenDiscord();
        }

        GatherBuddy.VulcanGatherPanel?.DrawQuickSettingsButton();
    }

    private static void ImportTeamCraftList(AutoGatherList list)
    {
        string clipboardText;
        try
        {
            clipboardText = ImGui.GetClipboardText() ?? string.Empty;
        }
        catch
        {
            clipboardText = string.Empty;
        }

        if (string.IsNullOrEmpty(clipboardText))
        {
            M3Snackbar.Show("剪贴板为空。", severity: M3Severity.Error);
            return;
        }

        try
        {
            var matches = Regex.Matches(clipboardText, @"\b(\d+)x\s(.+)\b");
            Dictionary<ReadOnlySeString, uint>? diademItems = null;
            Lumina.Excel.ExcelSheet<Lumina.Excel.Sheets.Item>? itemSheet = null;
            Dictionary<string, IGatherable> normalItems = [with(GatherBuddy.GameData.Gatherables.Count + GatherBuddy.GameData.Fishes.Count)];
            foreach (var gatherableItem in GatherBuddy.GameData.Gatherables.Values)
            {
                normalItems[gatherableItem.Name[GatherBuddy.Language]] = gatherableItem;
            }

            foreach (var fishItem in GatherBuddy.GameData.Fishes.Values)
            {
                normalItems[fishItem.Name[GatherBuddy.Language]] = fishItem;
            }

            var added = 0;
            foreach (Match match in matches)
            {
                var quantity = uint.Parse(match.Groups[1].Value);
                var itemName = match.Groups[2].Value;

                if (normalItems.TryGetValue(itemName, out var item))
                {
                    if (item.Locations.Count == 0)
                    {
                        continue;
                    }
                }
                else
                {
                    itemSheet ??= Dalamud.GameData.GetExcelSheet<Lumina.Excel.Sheets.Item>(GatherBuddy.Language);
                    if (diademItems == null)
                    {
                        diademItems = new Dictionary<ReadOnlySeString, uint>(Diadem.ApprovedToRawItemIds.Count);
                        foreach (var (approvedId, rawItemId) in Diadem.ApprovedToRawItemIds)
                        {
                            diademItems[itemSheet.GetRow(approvedId).Name] = rawItemId;
                        }
                    }

                    if (!diademItems.TryGetValue(itemName, out var rawId))
                    {
                        continue;
                    }

                    if (GatherBuddy.GameData.Gatherables.TryGetValue(rawId, out var gatherable))
                    {
                        item = gatherable;
                    }
                    else if (GatherBuddy.GameData.Fishes.TryGetValue(rawId, out var fish))
                    {
                        item = fish;
                    }
                    else
                    {
                        continue;
                    }
                }

                if (!list.Add(item, quantity))
                {
                    list.SetQuantity(item, quantity + list.Quantities[item]);
                }

                ++added;
            }

            _plugin.AutoGatherListsManager.Save();
            if (list.Enabled)
            {
                _plugin.AutoGatherListsManager.SetActiveItems();
            }

            M3Snackbar.Show(added == 0 ? "剪贴板中没有找到可采集物品。" : $"已从 TeamCraft 添加 {added} 个物品。",
                severity: added == 0 ? M3Severity.Warning : M3Severity.Neutral);
            if (added > 0)
            {
                GatherBuddy.VulcanGatherPanel?.InvalidateCache();
            }
        }
        catch (Exception e)
        {
            Communicator.PrintClipboardMessage("导入自动采集列表时出错", e.ToString());
        }
    }

    private static void DrawAutoGatherListOption(string label, string tooltip, bool current, Action<bool> setter)
    {
        var value = current;
        if (M3Widgets.LabeledCheckbox(label, ref value, tooltip: tooltip) && value != current)
        {
            setter(value);
        }
    }

    private void DrawAutoGatherList(AutoGatherList list)
    {
        using var listId = ImRaii.PushId(RuntimeHelpers.GetHashCode(list));
        if (Ui.CommitField("##listName", "名称", list.Name, out var newName, SetInputWidth, 64))
        {
            _plugin.AutoGatherListsManager.ChangeName(list, newName);
        }

        ImGui.SameLine(0, M3.Space2);
        if (Ui.CommitField("##listDesc", "说明", list.Description, out var newDesc, 2 * SetInputWidth, 128))
        {
            _plugin.AutoGatherListsManager.ChangeDescription(list, newDesc);
        }

        var enabled = list.Enabled;
        var switchHeight = M3Widgets.SwitchSize().Y;
        var checkboxHeight = Ui.LabeledCheckboxHeight;
        var row = new Ui.Row(MathF.Max(switchHeight, checkboxHeight));
        row.Place(switchHeight);
        if (M3Widgets.Switch("##listEnabled", ref enabled) && enabled != list.Enabled)
        {
            _plugin.AutoGatherListsManager.ToggleList(list);
        }

        M3Tooltip.Hovered("采集本清单中已启用的物品。");
        row.NextText(enabled ? "已启用" : "已禁用", M3TextStyle.Muted, M3.Space2);
        row.Next(checkboxHeight, M3.Space3 * 2);
        DrawAutoGatherListOption("备用清单##list",
            "处理常规清单的途中会检查备用清单。\n"
          + "如果当前采集点没有普通清单中的物品，或所需数量均已达标，\n"
          + "GBR 会采集该采集点中属于备用清单的物品。",
            list.Fallback, v => _plugin.AutoGatherListsManager.SetFallback(list, v));
        row.Next(checkboxHeight, M3.Space3);
        DrawAutoGatherListOption("移除已完成物品##list",
            "背包中的数量达到目标后，从清单移除对应的已启用物品。",
            list.RemoveCompletedItems, v => _plugin.AutoGatherListsManager.SetRemoveCompletedItems(list, v));

        ImGui.Dummy(new Vector2(0, M3.Space1));
        GatherBuddy.VulcanGatherPanel?.DrawRequirementsStrip(list.Items);

        if (!ReferenceEquals(_autoGatherListsCache.ItemFilterList, list))
        {
            _autoGatherListsCache.ItemFilterList = list;
            _autoGatherListsCache.ItemFilter = string.Empty;
        }

        ImGui.Dummy(new Vector2(0, M3.Space1));
        var itemFilter = _autoGatherListsCache.ItemFilter;
        if (M3Widgets.SearchField("##autoGatherItemFilter", "搜索物品", ref itemFilter, 220f * M3.Scale))
        {
            _autoGatherListsCache.ItemFilter = itemFilter;
        }

        M3Tooltip.Hovered("按名称筛选物品。搜索时无法调整顺序。");

        var filteringItems = !string.IsNullOrWhiteSpace(_autoGatherListsCache.ItemFilter);
        var visibleItemIndices = new List<int>(list.Items.Count);
        if (!filteringItems)
        {
            for (var i = 0; i < list.Items.Count; ++i)
            {
                visibleItemIndices.Add(i);
            }
        }
        else
        {
            var filterKeywords = _autoGatherListsCache.ItemFilter.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (var i = 0; i < list.Items.Count; ++i)
            {
                var itemName = list.Items[i].Name[GatherBuddy.Language].ToString();
                if (Array.TrueForAll(filterKeywords, keyword => itemName.Contains(keyword, StringComparison.OrdinalIgnoreCase)))
                {
                    visibleItemIndices.Add(i);
                }
            }
        }

        var rowTop = ImGui.GetItemRectMin().Y;
        var rowHeight = ImGui.GetItemRectSize().Y;

        void SameRow(float height)
        {
            ImGui.SameLine(0, M3.Space1);
            ImGui.SetCursorScreenPos(new Vector2(ImGui.GetCursorScreenPos().X, rowTop + (rowHeight - height) * 0.5f));
        }

        SameRow(M3Widgets.IconButtonSize);
        if (M3Widgets.IconButton("##enableVisible", FontAwesomeIcon.Check, "启用当前显示的物品", enabled: visibleItemIndices.Count > 0))
        {
            var visibleItems = visibleItemIndices.ConvertAll(index => list.Items[index]);
            _plugin.AutoGatherListsManager.ChangeEnabled(list, visibleItems, true);
            GatherBuddy.VulcanGatherPanel?.InvalidateCache();
        }

        SameRow(M3Widgets.IconButtonSize);
        if (M3Widgets.IconButton("##disableVisible", FontAwesomeIcon.Ban, "禁用当前显示的物品", enabled: visibleItemIndices.Count > 0))
        {
            var visibleItems = visibleItemIndices.ConvertAll(index => list.Items[index]);
            _plugin.AutoGatherListsManager.ChangeEnabled(list, visibleItems, false);
            GatherBuddy.VulcanGatherPanel?.InvalidateCache();
        }

        SameRow(ImGui.GetTextLineHeight());
        M3Text.Draw(filteringItems ? $"显示 {visibleItemIndices.Count} / {list.Items.Count} 项" : $"共 {list.Items.Count} 项", M3TextStyle.Muted);

        if (!ReferenceEquals(_autoGatherListsCache.ExcludedList, list) || _autoGatherListsCache.ExcludedListCount != list.Items.Count)
        {
            var excludedGatherables = new List<IGatherable>(list.Items.Count);
            foreach (var listItem in list.Items)
            {
                if (listItem is Gatherable)
                {
                    excludedGatherables.Add(listItem);
                }
            }

            _autoGatherListsCache.SetExcludedGatherbales(excludedGatherables);
            _autoGatherListsCache.ExcludedList = list;
            _autoGatherListsCache.ExcludedListCount = list.Items.Count;
        }

        var gatherables = _autoGatherListsCache.FilteredGatherables;
        var addRow = new Ui.Row(M3Widgets.ComboHeight);
        addRow.Place(ImGui.GetFrameHeight());
        if (M3Widgets.IconButton("##add", FontAwesomeIcon.Plus, "将选中的物品添加到清单末尾", M3ButtonStyle.Tonal,
                diameter: ImGui.GetFrameHeight(), enabled: _autoGatherListsCache.NewGatherableIdx < gatherables.Count))
        {
            _plugin.AutoGatherListsManager.AddItem(list, gatherables[_autoGatherListsCache.NewGatherableIdx]);
            GatherBuddy.VulcanGatherPanel?.InvalidateCache();
        }

        addRow.Next(M3Widgets.ComboHeight, M3.Space1);
        var idx = _autoGatherListsCache.NewGatherableIdx;
        if (DrawFilteredGatherableCombo("##newItem", ref idx, "添加物品", SetInputWidth * 1.25f))
        {
            _autoGatherListsCache.NewGatherableIdx = idx;
            _plugin.AutoGatherListsManager.AddItem(list, gatherables[idx]);
            GatherBuddy.VulcanGatherPanel?.InvalidateCache();
        }

        var sortMode = (int)GatherBuddy.Config.AutoGatherConfig.AutoGatherListSort;
        var segWidth = M3Widgets.SegmentedWidth(AutoGatherSortSegments);
        addRow.Next(M3Widgets.SegmentedHeight, M3.Space2);
        var pickedSort = M3Widgets.SegmentedButtons("##agSortMode", AutoGatherSortSegments, sortMode, segWidth);
        if (pickedSort >= 0 && pickedSort != sortMode)
        {
            GatherBuddy.Config.AutoGatherConfig.AutoGatherListSort = (AutoGatherConfig.AutoGatherListSortMode)pickedSort;
            GatherBuddy.Config.Save();
            GatherBuddy.VulcanGatherPanel?.InvalidateCache();
        }

        ImGui.Dummy(new Vector2(0, M3.Space1));
        GatherBuddy.VulcanGatherPanel?.DrawDetailedItemTable(list, visibleItemIndices, _autoGatherListsCache.ItemFilter, filteringItems);
    }

    private bool DrawFilteredGatherableCombo(string id, ref int index, string emptyText, float width)
    {
        var gatherables = _autoGatherListsCache.FilteredGatherables;
        return M3Widgets.Combo(id, ref index, gatherables.Count, i => gatherables[i].Name[GatherBuddy.Language], width, emptyText, true);
    }

    private static bool DrawSplitter(string id)
    {
        var scale = M3.Scale;
        var width = 8f * scale;
        ImGui.InvisibleButton(id, new Vector2(width, -1f));
        var hovered = ImGui.IsItemHovered();
        var active = ImGui.IsItemActive();
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var x = MathF.Round((min.X + max.X) * 0.5f);
        var s = M3.Scheme;
        ImGui.GetWindowDrawList().AddLine(new Vector2(x, min.Y + 4f * scale), new Vector2(x, max.Y - 4f * scale),
            M3.U32(active || hovered ? s.Primary : s.OutlineVariant, active ? 1f : hovered ? 0.8f : 0.55f), (active || hovered ? 2f : 1f) * scale);
        if (hovered || active)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);
        }

        return active;
    }

    private void DrawAutoGatherPage()
    {
        using var id = ImRaii.PushId("AutoGatherLists");
        GatherBuddy.VulcanGatherPanel?.DrawAutoGatherControls();

        var selectorWidth = AutoGatherListSelector.SelectorWidth;
        using (var child = ImRaii.Child("AutoGatherListSelector", new Vector2(selectorWidth, -1), false))
        {
            if (child)
            {
                _autoGatherListsCache.Selector.Draw();
            }
        }

        ImGui.SameLine(0f, 0f);
        if (DrawSplitter("##splitter"))
        {
            var delta = ImGui.GetIO().MouseDelta.X;
            selectorWidth += delta;
            selectorWidth = Math.Clamp(selectorWidth, 150f * Scale, ImGui.GetWindowWidth() * 0.5f);
            AutoGatherListSelector.SelectorWidth = selectorWidth;
        }

        ImGui.SameLine(0f, 0f);

        ItemDetailsWindow.Draw("列表详情", DrawAutoGatherListsLine, () =>
        {
            if (_autoGatherListsCache.Selector.Selected != null)
            {
                DrawAutoGatherList(_autoGatherListsCache.Selector.Selected);
            }
            else
            {
                M3Widgets.EmptyState("##noList", "未选择清单", "在左侧选择一个清单，或新建清单。", FontAwesomeIcon.Robot);
            }
        });
    }
}