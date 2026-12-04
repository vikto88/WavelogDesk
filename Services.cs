using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace WavelogDesk;

public static class ThemeManager
{
    static readonly Dictionary<string, string> Light = new()
    {
        ["Bg"] = "#F3F5F9", ["Surface"] = "#FFFFFF", ["Line"] = "#D9DEE8", ["Ink"] = "#1F2937",
        ["Muted"] = "#6B7280", ["Accent"] = "#2563EB", ["Navy"] = "#14213D", ["InputBg"] = "#FFFFFF",
        ["InputOff"] = "#EEF1F6", ["GridHead"] = "#EEF1F7", ["GridAlt"] = "#F8FAFD", ["GridHover"] = "#EFF4FF",
        ["GridSel"] = "#DBEAFE", ["InfoBg"] = "#EAF2FF", ["InfoInk"] = "#1E40AF", ["BtnBg"] = "#FFFFFF",
        ["ScrollThumb"] = "#C5CBD8", ["StatBg"] = "#F5F7FB"
    };

    static readonly Dictionary<string, string> Dark = new()
    {
        ["Bg"] = "#0F1621", ["Surface"] = "#18212F", ["Line"] = "#2B384C", ["Ink"] = "#E5E9F0",
        ["Muted"] = "#93A0B5", ["Accent"] = "#3B82F6", ["Navy"] = "#0A101A", ["InputBg"] = "#121A27",
        ["InputOff"] = "#1C2636", ["GridHead"] = "#1F2A3B", ["GridAlt"] = "#161F2C", ["GridHover"] = "#1E2B40",
        ["GridSel"] = "#24406B", ["InfoBg"] = "#16294A", ["InfoInk"] = "#BFD6FF", ["BtnBg"] = "#202C3F",
        ["ScrollThumb"] = "#3A4A63", ["StatBg"] = "#1B2535"
    };

    public static void Apply(string theme, double fontSize)
    {
        var map = theme == "dark" ? Dark : Light;
        var res = Application.Current.Resources;
        foreach (var kv in map)
            res[kv.Key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(kv.Value));
        res["FontBase"] = fontSize;
        res["FontSmall"] = Math.Max(9.0, fontSize - 1);
        res["FontCap"] = Math.Max(9.0, fontSize - 3);
    }
}

public static class AutoStart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "WavelogDesk";

    public static void Set(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
            if (key == null) return;
            if (on)
            {
                var p = Environment.ProcessPath;
                // при запуске через "dotnet run" путь указывает на dotnet.exe — такой автозапуск не нужен
                if (string.IsNullOrEmpty(p) ||
                    Path.GetFileNameWithoutExtension(p).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) return;
                key.SetValue(ValueName, "\"" + p + "\"");
            }
            else
            {
                key.DeleteValue(ValueName, false);
            }
        }
        catch { }
    }
}

public static class HotkeyUtil
{
    static readonly Dictionary<Key, string> Names = new()
    {
        [Key.Escape] = "Esc",
        [Key.Return] = "Enter",
        [Key.Back] = "Backspace",
        [Key.Delete] = "Del",
        [Key.Insert] = "Ins",
        [Key.Prior] = "PgUp",
        [Key.Next] = "PgDn",
        [Key.OemComma] = ",",
        [Key.OemPeriod] = ".",
        [Key.Space] = "Space",
        [Key.Tab] = "Tab"
    };

    static string KeyName(Key key)
    {
        if (Names.TryGetValue(key, out var n)) return n;
        if (key >= Key.D0 && key <= Key.D9) return ((int)key - (int)Key.D0).ToString();
        return key.ToString();
    }

    public static string Format(ModifierKeys mods, Key key)
    {
        var parts = new List<string>();
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(KeyName(key));
        return string.Join("+", parts);
    }

    public static bool TryParse(string spec, out ModifierKeys mods, out Key key)
    {
        mods = ModifierKeys.None;
        key = Key.None;
        if (string.IsNullOrWhiteSpace(spec)) return false;

        var tokens = spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) return false;

        for (int i = 0; i < tokens.Length - 1; i++)
        {
            switch (tokens[i].ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= ModifierKeys.Control; break;
                case "alt": mods |= ModifierKeys.Alt; break;
                case "shift": mods |= ModifierKeys.Shift; break;
                case "win": case "windows": mods |= ModifierKeys.Windows; break;
                default: return false;
            }
        }

        var last = tokens[tokens.Length - 1];
        foreach (var kv in Names)
        {
            if (kv.Value.Equals(last, StringComparison.OrdinalIgnoreCase)) { key = kv.Key; return true; }
        }
        if (last.Length == 1 && char.IsDigit(last[0]))
        {
            key = (Key)((int)Key.D0 + (last[0] - '0'));
            return true;
        }
        if (!int.TryParse(last, out _) && Enum.TryParse(last, true, out Key k) && k != Key.None)
        {
            key = k;
            return true;
        }
        return false;
    }

    static bool IsTypingKey(Key k) =>
        (k >= Key.A && k <= Key.Z) || (k >= Key.D0 && k <= Key.D9) || k == Key.Space;

    public static bool Matches(KeyEventArgs e, string spec)
    {
        if (string.IsNullOrWhiteSpace(spec) || !TryParse(spec, out var mods, out var key)) return false;
        var pressed = e.Key == Key.System ? e.SystemKey : e.Key;
        if (pressed != key || Keyboard.Modifiers != mods) return false;
        // одиночные буквы и цифры не перехватываем, пока пользователь печатает в поле ввода
        if (mods == ModifierKeys.None && IsTypingKey(key) &&
            Keyboard.FocusedElement is System.Windows.Controls.TextBox) return false;
        return true;
    }
}

/// <summary>Ограничивает ввод в TextBox: только цифры и (по желанию) одна точка; запятая превращается в точку.</summary>
public static class InputFilter
{
    static bool Valid(string text, bool allowDot)
    {
        int dots = 0;
        foreach (var ch in text)
        {
            if (ch == '.' && allowDot) dots++;
            else if (!char.IsAsciiDigit(ch)) return false;
        }
        return dots <= 1;
    }

    static string After(TextBox box, string input) =>
        box.Text.Remove(box.SelectionStart, box.SelectionLength).Insert(box.SelectionStart, input);

    static void Insert(TextBox box, string text)
    {
        int start = box.SelectionStart;
        box.SelectedText = text;
        box.Select(start + text.Length, 0);
    }

    public static void Attach(TextBox box, bool allowDot)
    {
        box.PreviewTextInput += (_, e) =>
        {
            var t = allowDot ? e.Text.Replace(',', '.') : e.Text;
            if (!Valid(After(box, t), allowDot)) { e.Handled = true; return; }
            if (t != e.Text) { e.Handled = true; Insert(box, t); }
        };

        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Space) e.Handled = true; // пробел не создаёт TextInput, блокируем отдельно
        };

        DataObject.AddPastingHandler(box, (_, e) =>
        {
            e.CancelCommand();
            if (!e.DataObject.GetDataPresent(DataFormats.UnicodeText)) return;
            var raw = e.DataObject.GetData(DataFormats.UnicodeText) as string ?? "";
            var t = raw.Trim().Replace(" ", "");
            if (allowDot) t = t.Replace(',', '.');
            if (t != "" && Valid(After(box, t), allowDot)) Insert(box, t);
        });
    }
}

/// <summary>Поле позывного: русские буквы превращаются в латинские по положению клавиш, допускаются только A-Z, 0-9 и "/"; всегда ЗАГЛАВНЫЕ.</summary>
public static class CallsignInput
{
    static readonly Dictionary<char, char> Map = new()
    {
        ['й'] = 'q', ['ц'] = 'w', ['у'] = 'e', ['к'] = 'r', ['е'] = 't', ['н'] = 'y',
        ['г'] = 'u', ['ш'] = 'i', ['щ'] = 'o', ['з'] = 'p',
        ['ф'] = 'a', ['ы'] = 's', ['в'] = 'd', ['а'] = 'f', ['п'] = 'g', ['р'] = 'h',
        ['о'] = 'j', ['л'] = 'k', ['д'] = 'l',
        ['я'] = 'z', ['ч'] = 'x', ['с'] = 'c', ['м'] = 'v', ['и'] = 'b', ['т'] = 'n', ['ь'] = 'm'
    };

    static string Clean(string input)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var raw in input)
        {
            var ch = char.ToLowerInvariant(raw);
            if (Map.TryGetValue(ch, out var lat)) sb.Append(char.ToUpperInvariant(lat));
            else if ((ch >= 'a' && ch <= 'z') || char.IsAsciiDigit(ch) || ch == '/') sb.Append(char.ToUpperInvariant(ch));
            // всё остальное (пробелы, знаки, другие символы) отбрасываем
        }
        return sb.ToString();
    }

    static void Insert(TextBox box, string text)
    {
        int start = box.SelectionStart;
        box.SelectedText = text;
        box.Select(start + text.Length, 0);
    }

    public static void Attach(TextBox box)
    {
        box.PreviewTextInput += (_, e) =>
        {
            var t = Clean(e.Text);
            if (t == e.Text) return;      // уже подходит — пусть вводится как обычно
            e.Handled = true;
            if (t != "") Insert(box, t);
        };

        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Space) e.Handled = true;
        };

        DataObject.AddPastingHandler(box, (_, e) =>
        {
            e.CancelCommand();
            if (!e.DataObject.GetDataPresent(DataFormats.UnicodeText)) return;
            var t = Clean(e.DataObject.GetData(DataFormats.UnicodeText) as string ?? "");
            if (t != "") Insert(box, t);
        });
    }
}
