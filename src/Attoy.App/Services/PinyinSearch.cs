using System.Text;

namespace Attoy.App.Services;

/// <summary>Deterministic pinyin initials/full-syllable matcher backed by the embedded CJK syllable table (with fallback for tests).</summary>
public static class PinyinSearch
{
    private static readonly Lazy<IReadOnlyDictionary<char, string>> Table = new(LoadTable);
    private static readonly Dictionary<char, string> Syllables = new()
    {
        ['主'] = "zhu", ['机'] = "ji", ['终'] = "zhong", ['端'] = "duan", ['工'] = "gong", ['作'] = "zuo", ['区'] = "qu",
        ['监'] = "jian", ['控'] = "kong", ['台'] = "tai", ['会'] = "hui", ['话'] = "hua", ['日'] = "ri", ['志'] = "zhi",
        ['密'] = "mi", ['钥'] = "yao", ['匙'] = "shi", ['链'] = "lian", ['跳'] = "tiao", ['板'] = "ban", ['路'] = "lu", ['由'] = "you",
        ['代'] = "dai", ['理'] = "li", ['配'] = "pei", ['置'] = "zhi", ['端'] = "duan", ['口'] = "kou", ['转'] = "zhuan", ['发'] = "fa",
        ['已'] = "yi", ['知'] = "zhi", ['快'] = "kuai", ['捷'] = "jie", ['命'] = "ming", ['令'] = "ling", ['设'] = "she", ['置'] = "zhi",
        ['文'] = "wen", ['件'] = "jian", ['传'] = "chuan", ['输'] = "shu", ['助'] = "zhu", ['手'] = "shou", ['笔'] = "bi", ['记'] = "ji",
        ['新'] = "xin", ['建'] = "jian", ['本'] = "ben", ['地'] = "di", ['窗'] = "chuang", ['关'] = "guan", ['闭'] = "bi",
        ['分'] = "fen", ['屏'] = "ping", ['标'] = "biao", ['签'] = "qian", ['广'] = "guang", ['播'] = "bo", ['输'] = "shu", ['入'] = "ru",
        ['连'] = "lian", ['接'] = "jie", ['打'] = "da", ['开'] = "kai", ['页'] = "ye", ['面'] = "mian", ['搜'] = "sou", ['索'] = "suo",
        ['切'] = "qie", ['换'] = "huan", ['深'] = "shen", ['色'] = "se", ['锁'] = "suo", ['定'] = "ding", ['应'] = "ying", ['用'] = "yong",
        ['导'] = "dao", ['出'] = "chu", ['诊'] = "zhen", ['断'] = "duan", ['安'] = "an", ['全'] = "quan", ['系'] = "xi", ['统'] = "tong",
        ['备'] = "bei", ['份'] = "fen", ['同'] = "tong", ['步'] = "bu", ['更'] = "geng", ['更'] = "geng", ['版'] = "ban", ['说'] = "shuo", ['明'] = "ming",
        ['日'] = "ri", ['志'] = "zhi", ['管'] = "guan", ['理'] = "li", ['面'] = "mian", ['板'] = "ban", ['会'] = "hui", ['话'] = "hua",
        ['热'] = "re", ['键'] = "jian", ['隐'] = "yin", ['藏'] = "cang", ['主'] = "zhu", ['题'] = "ti", ['语'] = "yu", ['言'] = "yan",
    };

    private static IReadOnlyDictionary<char, string> LoadTable()
    {
        var map = new Dictionary<char, string>(Syllables);
        try
        {
            using var stream = typeof(PinyinSearch).Assembly.GetManifestResourceStream("Attoy.App.Resources.pinyin.txt");
            if (stream is not null)
            {
                using var reader = new StreamReader(stream, Encoding.UTF8);
                while (reader.ReadLine() is { } line)
                {
                    var space = line.IndexOf(' ');
                    if (space != 1 || line.Length <= 2) continue;
                    var ch = line[0];
                    var syllable = line[2..].Trim();
                    if (syllable.Length is > 0 and <= 16 && syllable.All(char.IsAsciiLetter))
                        map[ch] = syllable;
                }
            }
        }
        catch (Exception) { }
        return map;
    }

    private static bool TrySyllable(char ch, out string syllable)
    {
        if (Table.Value.TryGetValue(ch, out var found)) { syllable = found; return true; }
        syllable = string.Empty;
        return false;
    }

    private static readonly IReadOnlyDictionary<string, string> Phrases = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["重庆"] = "chong|qing", ["银行"] = "yin|hang", ["行业"] = "hang|ye", ["行长"] = "hang|zhang",
        ["音乐"] = "yin|yue", ["乐器"] = "yue|qi", ["快乐"] = "kuai|le", ["成长"] = "cheng|zhang",
        ["长城"] = "chang|cheng", ["长度"] = "chang|du", ["重量"] = "zhong|liang", ["重新"] = "chong|xin",
        ["重复"] = "chong|fu", ["重要"] = "zhong|yao", ["行为"] = "xing|wei", ["行走"] = "xing|zou",
        ["觉得"] = "jue|de", ["了解"] = "liao|jie", ["为了"] = "wei|le", ["还是"] = "hai|shi",
        ["归还"] = "gui|huan", ["参与"] = "can|yu", ["角度"] = "jiao|du", ["角色"] = "jue|se",
        ["便宜"] = "pian|yi", ["方便"] = "fang|bian", ["背包"] = "bei|bao", ["曾经"] = "ceng|jing",
    };

    private static int LongestPhraseAt(string text, int index, out string phrase)
    {
        foreach (var candidate in Phrases.Keys.OrderByDescending(key => key.Length))
        {
            if (index + candidate.Length <= text.Length && string.CompareOrdinal(text, index, candidate, 0, candidate.Length) == 0)
            {
                phrase = candidate;
                return candidate.Length;
            }
        }
        phrase = string.Empty;
        return 0;
    }

    public static string Initials(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var builder = new StringBuilder();
        var value = text;
        for (var i = 0; i < value.Length;)
        {
            var phraseLength = LongestPhraseAt(value, i, out var phrase);
            if (phraseLength > 0)
            {
                foreach (var part in Phrases[phrase].Split('|')) builder.Append(part[0]);
                i += phraseLength;
                continue;
            }
            var ch = value[i++];
            if (TrySyllable(ch, out var syllable)) builder.Append(syllable[0]);
            else if (char.IsAsciiLetterOrDigit(ch)) builder.Append(char.ToLowerInvariant(ch));
        }
        return builder.ToString();
    }

    public static string Full(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var builder = new StringBuilder();
        var value = text;
        for (var i = 0; i < value.Length;)
        {
            var phraseLength = LongestPhraseAt(value, i, out var phrase);
            if (phraseLength > 0)
            {
                builder.Append(Phrases[phrase].Replace("|", string.Empty));
                i += phraseLength;
                continue;
            }
            var ch = value[i++];
            if (TrySyllable(ch, out var syllable)) builder.Append(syllable);
            else if (char.IsAsciiLetterOrDigit(ch)) builder.Append(char.ToLowerInvariant(ch));
        }
        return builder.ToString();
    }

    public static bool Matches(string? text, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        if (string.IsNullOrEmpty(text)) return false;
        var trimmed = query.Trim();
        if (text.Contains(trimmed, StringComparison.OrdinalIgnoreCase)) return true;
        var initials = Initials(trimmed);
        if (initials.Length >= 2 && Initials(text).StartsWith(initials, StringComparison.OrdinalIgnoreCase)) return true;
        if (trimmed.Length >= 3 && Full(text).StartsWith(Full(trimmed), StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
