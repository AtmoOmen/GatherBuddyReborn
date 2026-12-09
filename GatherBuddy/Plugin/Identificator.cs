using Dalamud.Game;
using GatherBuddy.Classes;
using GatherBuddy.Utility;
using System;
using System.Collections.Frozen;
using System.Collections.Generic;

namespace GatherBuddy.Plugin;

public class Identificator
{
    public const int MaxDistance = 4;

    private readonly GameData _data;
    private readonly FrozenDictionary<string, Gatherable>[] _gatherableFromLanguage;
    private readonly FrozenDictionary<string, Fish>[] _fishFromLanguage;

    public Identificator()
    {
        _data = GatherBuddy.GameData;
        const int languageCount = (int)MultiString.SimplifiedChinese + 1;
        var language = (int)GatherBuddy.Language;
        var primary = language is >= 0 and < languageCount ? language : (int)ClientLanguage.English;
        var languages = new ClientLanguage[languageCount];
        for (var offset = 0; offset < languageCount; offset++)
            languages[offset] = (ClientLanguage)((primary + offset) % languageCount);

        _gatherableFromLanguage = Array.ConvertAll(languages, CreateGatherableDictionary);
        _fishFromLanguage = Array.ConvertAll(languages, CreateFishDictionary);
    }

    private FrozenDictionary<string, Gatherable> CreateGatherableDictionary(ClientLanguage l)
    {
        var dict = new Dictionary<string, Gatherable>(_data.Gatherables.Count);
        foreach (var gatherable in _data.Gatherables.Values)
        {
            var localizedName = gatherable.Name[l];
            if (string.IsNullOrWhiteSpace(localizedName))
            {
                continue;
            }

            var name = localizedName.ToLowerInvariant();
            if (!dict.TryAdd(name, gatherable))
            {
                for (var i = 2; i < 10; ++i)
                {
                    if (dict.TryAdd(name + $" ({i})", gatherable))
                    {
                        break;
                    }
                }
            }
        }

        return dict.ToFrozenDictionary();
    }

    private FrozenDictionary<string, Fish> CreateFishDictionary(ClientLanguage l)
    {
        var dict = new Dictionary<string, Fish>(_data.Fishes.Count);
        foreach (var fish in _data.Fishes.Values)
        {
            var localizedName = fish.Name[l];
            if (string.IsNullOrWhiteSpace(localizedName))
            {
                continue;
            }

            var name = localizedName.ToLowerInvariant();
            if (!dict.TryAdd(name, fish))
            {
                for (var i = 2; i < 10; ++i)
                {
                    if (dict.TryAdd(name + $" ({i})", fish))
                    {
                        break;
                    }
                }
            }
        }

        return dict.ToFrozenDictionary();
    }

    private static bool SearchContains<T>(FrozenDictionary<string, T> dict, string name, out T? ret) where T : class
    {
        ret = null;
        var length = int.MaxValue;
        foreach (var (n, obj) in dict)
        {
            if (length < 0)
            {
                if (n.Length >= -length || !n.StartsWith(name))
                {
                    continue;
                }

                ret = obj;
                length = -n.Length;
            }
            else if (n.Length < length)
            {
                if (!n.Contains(name))
                {
                    continue;
                }

                ret = obj;
                if (n.StartsWith(name))
                {
                    length = -n.Length;
                }
                else
                {
                    length = n.Length;
                }
            }
            else if (n.StartsWith(name))
            {
                ret = obj;
                length = -n.Length;
            }
        }

        return ret != null;
    }

    private static T? SearchExact<T>(FrozenDictionary<string, T>[] dictionaries, string itemNameLower) where T : class
    {
        // The current language is first, followed by the available query aliases.
        foreach (var dict in dictionaries)
        {
            if (dict.TryGetValue(itemNameLower, out var item))
            {
                return item;
            }
        }

        return null;
    }

    // Generic IPC lookup must consider exact fish names before approximate gathering item matches.
    internal uint IdentifyItem(string itemName)
    {
        if (itemName.Length == 0)
        {
            return 0;
        }

        var itemNameLower = itemName.ToLowerInvariant();
        return SearchExact(_gatherableFromLanguage, itemNameLower)?.ItemId
            ?? SearchExact(_fishFromLanguage, itemNameLower)?.ItemId
            ?? IdentifyGatherableApproximate(itemNameLower)?.ItemId
            ?? IdentifyFishApproximate(itemNameLower)?.ItemId
            ?? 0;
    }

    public Gatherable? IdentifyGatherable(string itemName)
    {
        if (itemName.Length == 0)
        {
            return null;
        }

        var itemNameLower = itemName.ToLowerInvariant();
        return SearchExact(_gatherableFromLanguage, itemNameLower) ?? IdentifyGatherableApproximate(itemNameLower);
    }

    private Gatherable? IdentifyGatherableApproximate(string itemNameLower)
    {
        // Search for the shortest object in the current language that starts with the given string.
        // If none does, use the shortest object that contains the given string.
        if (SearchContains(_gatherableFromLanguage[0], itemNameLower, out var ret))
        {
            return ret;
        }

        // Check for fuzzy matches up to the given MaxDistance.
        return _data.GatherablesTrie.FuzzyFind(itemNameLower, MaxDistance, out var data) < MaxDistance ? data : null;
    }

    public Fish? IdentifyFish(string itemName)
    {
        if (itemName.Length == 0)
        {
            return null;
        }

        var itemNameLower = itemName.ToLowerInvariant();
        return SearchExact(_fishFromLanguage, itemNameLower) ?? IdentifyFishApproximate(itemNameLower);
    }

    private Fish? IdentifyFishApproximate(string itemNameLower)
    {
        if (SearchContains(_fishFromLanguage[0], itemNameLower, out var ret))
        {
            return ret;
        }

        return _data.FishTrie.FuzzyFind(itemNameLower, MaxDistance, out var data) < MaxDistance ? data : null;
    }
}
