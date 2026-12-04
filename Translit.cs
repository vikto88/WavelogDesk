using System.Globalization;
using System.Text;

namespace WavelogDesk;

/// <summary>Транслитерация в ASCII для полей ADIF, где допустимы только латинские символы (оригинал уходит в *_INTL).</summary>
public static class Translit
{
    static readonly Dictionary<char, string> Map = new()
    {
        // русский (ГОСТ 7.79, система Б, упрощённо)
        ['а'] = "a", ['б'] = "b", ['в'] = "v", ['г'] = "g", ['д'] = "d", ['е'] = "e", ['ё'] = "yo",
        ['ж'] = "zh", ['з'] = "z", ['и'] = "i", ['й'] = "y", ['к'] = "k", ['л'] = "l", ['м'] = "m",
        ['н'] = "n", ['о'] = "o", ['п'] = "p", ['р'] = "r", ['с'] = "s", ['т'] = "t", ['у'] = "u",
        ['ф'] = "f", ['х'] = "kh", ['ц'] = "ts", ['ч'] = "ch", ['ш'] = "sh", ['щ'] = "shch",
        ['ъ'] = "", ['ы'] = "y", ['ь'] = "", ['э'] = "e", ['ю'] = "yu", ['я'] = "ya",
        // украинский, белорусский
        ['і'] = "i", ['ї'] = "yi", ['є'] = "ye", ['ґ'] = "g", ['ў'] = "u",
        // казахский, узбекский, киргизский и др. (кириллица)
        ['қ'] = "q", ['ғ'] = "gh", ['ҳ'] = "h", ['ә'] = "a", ['ө'] = "o",
        ['ү'] = "u", ['ұ'] = "u", ['ң'] = "ng", ['һ'] = "h", ['ӣ'] = "i",
        // латиница с особыми буквами, которые не раскладываются на основу и значок
        ['ß'] = "ss", ['æ'] = "ae", ['œ'] = "oe", ['ø'] = "o", ['ł'] = "l", ['đ'] = "d", ['ð'] = "d", ['þ'] = "th",
        ['ı'] = "i",
        // типографские знаки, у которых нет ASCII-разложения
        ['«'] = "\"", ['»'] = "\"", ['“'] = "\"", ['”'] = "\"", ['„'] = "\"", ['‘'] = "'", ['’'] = "'",
        ['—'] = "-", ['–'] = "-", ['…'] = "...", ['№'] = "No", ['\u00A0'] = " ",
    };

    public static string ToAscii(string s)
    {
        var sb = new StringBuilder(s.Length + 8);
        foreach (var raw in s.Normalize(NormalizationForm.FormC))
        {
            if (raw < 128) { sb.Append(raw); continue; }

            var lower = char.ToLowerInvariant(raw);
            if (Map.TryGetValue(lower, out var t))
            {
                // заглавная буква: «Ж» → «Zh», «Щ» → «Shch»
                if (char.IsUpper(raw) && t.Length > 0)
                    sb.Append(char.ToUpperInvariant(t[0])).Append(t, 1, t.Length - 1);
                else
                    sb.Append(t);
                continue;
            }

            // é → e, ü → u: раскладываем и отбрасываем диакритику
            var d = raw.ToString().Normalize(NormalizationForm.FormD);
            bool any = false;
            foreach (var c in d)
            {
                if (c < 128) { sb.Append(c); any = true; }
                else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) { }
            }
            if (!any) sb.Append('?');
        }
        return sb.ToString();
    }
}
