using FFXIVClientStructs.FFXIV.Client.Game;
using GatherBuddy.AutoGather.Collectables;
using GatherBuddy.Automation;
using GatherBuddy.Classes;
using GatherBuddy.Helpers;
using GatherBuddy.Plugin;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace GatherBuddy.AutoGather
{
    public partial class AutoGather
    {
        private (uint ItemId, long Deadline, bool ActionRequested) _fishingCollectablePreparation;

        private static readonly List<string> CollectablePatterns =
        [
            "collectability of",
            "収集価値",
            "收藏价值",
            "收藏價值",
            "Sammlerwert",
            "Valeur de collection"
        ];

        private unsafe bool PrepareFishingCollectableMode(Fish fish)
        {
            var action = Actions.CollectorsGlove;
            if (!fish.ItemData.IsCollectable || Player.HasAnyStatus(action.StatusProvide))
            {
                _fishingCollectablePreparation = default;
                return true;
            }

            var now = Environment.TickCount64;
            if (_fishingCollectablePreparation.ItemId != fish.ItemId)
            {
                if (AutoHook.GetAutoStartFishing?.Invoke() == true)
                    AutoHook.SetAutoStartFishing?.Invoke(false);
                if (AutoHook.GetPluginState?.Invoke() == true)
                    AutoHook.SetPluginState?.Invoke(false);

                _fishingCollectablePreparation = (fish.ItemId, now + 5000, false);
            }

            if (now >= _fishingCollectablePreparation.Deadline)
            {
                const string message = "无法开启「收藏品采集」。请确认已解锁该技能，并处于可使用技能的状态。";
                Communicator.PrintError(message);
                AbortAutoGather(message);
                return false;
            }

            AutoStatus = "正在开启收藏品采集...";
            var actions = ActionManager.Instance();
            if (!_fishingCollectablePreparation.ActionRequested && actions != null
                && actions->GetActionStatus(ActionType.Action, action.ActionId) == 0)
            {
                _fishingCollectablePreparation.ActionRequested = actions->UseAction(ActionType.Action, action.ActionId);
            }

            return false;
        }

        private unsafe bool HandleFishingCollectable()
        {
            if (!GatherBuddy.Config.AutoGatherConfig.AutoCollectablesFishing)
            {
                return false;
            }

            var addon = SelectYesnoAddon;
            if (addon == null || !addon->IsReady)
            {
                return false;
            }

            var master = new AddonMaster.SelectYesno(addon);
            var text = master.TextLegacy;

            if (!CollectablePatterns.Exists(text.Contains))
            {
                GatherBuddy.Log.Debug($"[AutoCollectable] 确认对话框提示与收藏品模式不匹配: {text}");
                return false;
            }

            GatherBuddy.Log.Debug($"[AutoCollectable] 检测到收藏品对话框，文本: {text}");

            if (addon->AtkValuesCount < 15)
            {
                GatherBuddy.Log.Debug($"[AutoCollectable] AtkValues 不足（{addon->AtkValuesCount}），无法读取物品 ID");
                return false;
            }

            var itemIdEncoded = addon->AtkValues[14].UInt;
            if (itemIdEncoded < 500000)
            {
                GatherBuddy.Log.Debug($"[AutoCollectable] 无效的编码物品 ID: {itemIdEncoded}");
                return false;
            }

            var itemId = itemIdEncoded - 500000;
            GatherBuddy.Log.Debug($"[AutoCollectable] 已提取物品 ID: {itemId}（来自编码值 {itemIdEncoded}）");

            var itemSheet = Dalamud.GameData.GetExcelSheet<Item>();
            var item = itemSheet.GetRowOrDefault(itemId);

            if (item == null || item.Value.RowId == 0)
            {
                GatherBuddy.Log.Debug($"[AutoCollectable] 找不到 ID 为 {itemId} 的物品");
                return false;
            }

            var itemValue = item.Value;
            if (!itemValue.IsCollectable)
            {
                GatherBuddy.Log.Debug($"[AutoCollectable] 物品 [{itemValue.RowId}] {itemValue.Name} 不是收藏品");
                return false;
            }

            GatherBuddy.Log.Debug($"[AutoCollectable] 检测到物品 [{itemValue.RowId}] {itemValue.Name}");

            var score = Regex.Match(text, @"\d+(?:[,. '’\u00a0\u202f]\d{3})*").Value;
            if (!int.TryParse(Regex.Replace(score, @"\D", string.Empty), out var value))
            {
                GatherBuddy.Log.Debug($"[AutoCollectable] 无法从文本解析收藏价值");
                return false;
            }

            if (CollectableInventoryHelper.GetMinimumShopCollectability(itemId) is not { } minimum)
            {
                return false;
            }

            var accept = value >= minimum;
            var button = accept ? addon->YesButton : addon->NoButton;
            if (button == null || !button->IsEnabled)
            {
                return false;
            }

            GatherBuddy.Log.Debug($"[AutoCollectable] {itemValue.Name}: 收藏价值 {value}，最低要求 {minimum}，接受={accept}");
            Callback.Fire(&addon->AtkUnitBase, true, accept ? 0 : 1);
            return true;
        }
    }
}
