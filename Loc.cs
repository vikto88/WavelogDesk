using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Runtime.CompilerServices;

namespace WavelogDesk;

/// <summary>
/// Английский интерфейс. Тексты в программе написаны по-русски; при включённом английском
/// они переводятся на выходе: в окнах (при загрузке каждого элемента и при смене его текста),
/// в диалогах (обёртка MessageBox) и в строках, которые код передаёт в окна.
/// Цельные тексты ищутся в словаре точно, а строки с подставленными значениями — по фрагментам.
/// </summary>
public static partial class Loc
{
    /// <summary>Перевод включён (загружен файл языка).</summary>
    public static bool Active { get; private set; }

    /// <summary>Язык для дат (названия дней и месяцев): язык файла перевода, иначе русский.</summary>
    public static CultureInfo Culture { get; private set; } = new CultureInfo("ru-RU");

    static Dictionary<string, string> _exact = new();
    static Regex? _phraseRx;
    static Dictionary<string, string> _phrases = new();
    static readonly Dictionary<string, string> _cache = new();
    static readonly ConditionalWeakTable<DependencyObject, HashSet<DependencyProperty>> _watched = new();
    static bool _busy;

    // правила для чисел, единиц и порядка слов (из раздела [rules] файла перевода)
    static readonly List<(Regex Re, string Rep)> Rules = new();

    /// <summary>Папки с файлами перевода: рядом с программой и в %AppData%\WavelogDesk\lang (второй важнее).</summary>
    static IEnumerable<string> LangDirs()
    {
        yield return Path.Combine(AppContext.BaseDirectory, "lang");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WavelogDesk", "lang");
    }

    static IEnumerable<string> LangFiles(string code)
    {
        foreach (var d in LangDirs())
        {
            var f = Path.Combine(d, code + ".txt");
            if (File.Exists(f)) yield return f;
        }
    }

    /// <summary>Доступные языки: код файла (en, de, …) и название из строки «@name = …».</summary>
    public static List<(string Code, string Name)> Available()
    {
        var res = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in LangDirs())
        {
            try
            {
                if (!Directory.Exists(d)) continue;
                foreach (var f in Directory.GetFiles(d, "*.txt"))
                {
                    var code = Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
                    if (!Regex.IsMatch(code, @"^[a-z]{2,8}(-[a-z0-9]{1,8})?$")) continue;
                    var name = code;
                    foreach (var line in File.ReadLines(f, System.Text.Encoding.UTF8).Take(40))
                    {
                        var l = line.Trim().TrimStart('\uFEFF');
                        if (l.StartsWith("@name", StringComparison.OrdinalIgnoreCase))
                        {
                            var p = l.IndexOf('=');
                            if (p > 0 && l.Substring(p + 1).Trim() != "") name = l.Substring(p + 1).Trim();
                            break;
                        }
                    }
                    res[code] = name;
                }
            }
            catch (Exception ex) { AppLog.Write("Ошибка чтения списка языков", ex); }
        }
        return res.Select(kv => (kv.Key, kv.Value)).ToList();
    }

    /// <summary>Какой файл перевода нужен для настройки: "" — оставить русский. "auto" выбирает язык Windows,
    /// если для него есть файл; без файла русский и ряд соседних языков остаются по-русски, остальные получают en.</summary>
    static string ResolveCode(string setting)
    {
        if (string.IsNullOrWhiteSpace(setting) || setting == "ru") return "";
        if (setting != "auto") return LangFiles(setting).Any() ? setting : "";
        var culture = CultureInfo.CurrentUICulture;
        var full = culture.Name.ToLowerInvariant();
        var two = culture.TwoLetterISOLanguageName.ToLowerInvariant();
        if (full.Contains('-') && LangFiles(full).Any()) return full;
        if (LangFiles(two).Any()) return two;
        if (two is "ru" or "uk" or "be" or "kk" or "uz" or "ky" or "tg" or "hy" or "az" or "tt" or "mo") return "";
        return LangFiles("en").Any() ? "en" : "";
    }

    static string Unescape(string s)
    {
        if (s.IndexOf('\\') < 0) return s;
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 1 < s.Length)
            {
                var n = s[++i];
                sb.Append(n == 'n' ? '\n' : n == 't' ? '\t' : n);
            }
            else sb.Append(s[i]);
        }
        return sb.ToString();
    }

    static void LoadFile(string path)
    {
        string section = "exact";
        int lineNo = 0;
        foreach (var raw in File.ReadLines(path, System.Text.Encoding.UTF8))
        {
            lineNo++;
            var line = raw.TrimEnd('\r', '\n').TrimStart('\uFEFF');
            if (line.Trim() == "" || line.TrimStart().StartsWith("#") || line.TrimStart().StartsWith("@")) continue;
            if (line.StartsWith("[") && line.TrimEnd().EndsWith("]"))
            {
                section = line.Trim().Trim('[', ']').ToLowerInvariant();
                continue;
            }
            var p = line.IndexOf(" => ", StringComparison.Ordinal);
            if (p <= 0) continue;
            var key = line.Substring(0, p);
            var val = line.Substring(p + 4);
            try
            {
                if (section == "rules")
                    Rules.Add((new Regex(key.Trim(), RegexOptions.CultureInvariant), val));   // пробелы в замене сохраняются
                else if (section == "phrases") _phrases[Unescape(key.Trim())] = Unescape(val.Trim());
                else _exact[Unescape(key.Trim())] = Unescape(val.Trim());
            }
            catch (Exception ex)
            {
                AppLog.Write($"Файл перевода {Path.GetFileName(path)}, строка {lineNo}", ex);
            }
        }
    }

    public static void Init(string setting)
    {
        var code = ResolveCode(setting);
        Active = false;
        if (code == "") return;

        foreach (var f in LangFiles(code))
        {
            try { LoadFile(f); }
            catch (Exception ex) { AppLog.Write("Не удалось прочитать файл перевода " + f, ex); }
        }
        if (_exact.Count == 0 && _phrases.Count == 0 && Rules.Count == 0) return;
        Active = true;
        try { Culture = CultureInfo.GetCultureInfo(code); } catch (CultureNotFoundException) { Culture = CultureInfo.InvariantCulture; }

        if (_phrases.Count > 0)
        {
            var alts = _phrases.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape);
            _phraseRx = new Regex(@"(?<![А-Яа-яЁё])(?:" + string.Join("|", alts) + @")(?![А-Яа-яЁё])", RegexOptions.CultureInvariant);
        }

        EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded));
        // страховка: Loaded срабатывает не для всех элементов (например, для вкладок, которые ещё не выбраны),
        // поэтому при открытии окна и при смене вкладки дерево элементов обходится явно
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Primitives.Selector),
            System.Windows.Controls.Primitives.Selector.SelectionChangedEvent, new SelectionChangedEventHandler(OnTabChanged));
    }

    static void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is TabControl tc && ReferenceEquals(e.OriginalSource, tc))
            tc.Dispatcher.BeginInvoke(new Action(() => Walk(tc)), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Явный обход визуального дерева с переводом каждого элемента.</summary>
    public static void Walk(DependencyObject root)
    {
        if (!Active) return;
        if (root is FrameworkElement fe) TranslateElement(fe);
        if (root is not System.Windows.Media.Visual && root is not System.Windows.Media.Media3D.Visual3D) return;
        int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++) Walk(System.Windows.Media.VisualTreeHelper.GetChild(root, i));
    }

    static bool HasCyrillic(string s)
    {
        foreach (var c in s)
            if (c >= 'Ѐ' && c <= 'ӿ') return true;
        return false;
    }

    /// <summary>Переводит текст, если включён английский. Без кириллицы возвращается как есть.</summary>
    public static string T(string? s)
    {
        if (s == null) return "";
        if (!Active || s.Length == 0 || !HasCyrillic(s)) return s;

        lock (_cache)
        {
            if (_cache.TryGetValue(s, out var hit)) return hit;
        }

        string res;
        if (_exact.TryGetValue(s, out var ex)) res = ex;
        else if (_exact.TryGetValue(s.Trim(), out var ex2)) res = ex2;
        else
        {
            res = s;
            foreach (var (re, rep) in Rules) res = re.Replace(res, rep);
            if (_phraseRx != null)
                res = _phraseRx.Replace(res, m => _phrases.TryGetValue(m.Value, out var p) ? p : m.Value);
        }

        lock (_cache)
        {
            if (_cache.Count > 5000) _cache.Clear();
            _cache[s] = res;
        }
        return res;
    }

    // ---------- перевод элементов окон ----------

    static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;
        TranslateElement(fe);
        if (fe is Window w)
            w.Dispatcher.BeginInvoke(new Action(() => Walk(w)), System.Windows.Threading.DispatcherPriority.DataBind);
    }

    static void Watch(DependencyObject d, DependencyProperty p, Action<DependencyObject> onChange)
    {
        // по одному наблюдателю на свойство элемента: код может позже менять текст, подсказку и заголовок
        var set = _watched.GetOrCreateValue(d);
        if (!set.Add(p)) return;
        var desc = DependencyPropertyDescriptor.FromProperty(p, d.GetType());
        desc?.AddValueChanged(d, (_, _) =>
        {
            if (_busy) return;
            _busy = true;
            try { onChange(d); }
            finally { _busy = false; }
        });
    }

    static void TranslateInlines(InlineCollection inlines)
    {
        foreach (var inl in inlines)
        {
            if (inl is Run r)
            {
                if (!BindingOperations.IsDataBound(r, Run.TextProperty)) r.Text = T(r.Text);
            }
            else if (inl is Span sp) TranslateInlines(sp.Inlines);
        }
    }

    static void TranslateTextBlock(TextBlock tb)
    {
        if (BindingOperations.IsDataBound(tb, TextBlock.TextProperty)) return;
        if (tb.Inlines.Count > 1 || (tb.Inlines.FirstInline != null && tb.Inlines.FirstInline is not Run))
        {
            TranslateInlines(tb.Inlines);
            return;
        }
        var t = tb.Text;
        var n = T(t);
        if (n != t) tb.Text = n;
    }

    static void TranslateElement(FrameworkElement fe)
    {
        try
        {
            if (fe is Window w)
            {
                w.Title = T(w.Title);
                Watch(w, Window.TitleProperty, d => ((Window)d).Title = T(((Window)d).Title));
            }

            if (fe is TextBlock tb)
            {
                TranslateTextBlock(tb);
                Watch(tb, TextBlock.TextProperty, d => TranslateTextBlock((TextBlock)d));
            }

            if (fe is ContentControl cc && cc.Content is string cs && !BindingOperations.IsDataBound(cc, ContentControl.ContentProperty))
            {
                cc.Content = T(cs);
                Watch(cc, ContentControl.ContentProperty, d =>
                {
                    var c = (ContentControl)d;
                    if (c.Content is string s && !BindingOperations.IsDataBound(c, ContentControl.ContentProperty)) c.Content = T(s);
                });
            }

            if (fe is HeaderedContentControl hc && hc.Header is string hs && !BindingOperations.IsDataBound(hc, HeaderedContentControl.HeaderProperty))
            {
                hc.Header = T(hs);
                Watch(hc, HeaderedContentControl.HeaderProperty, d =>
                {
                    var h2 = (HeaderedContentControl)d;
                    if (h2.Header is string s && !BindingOperations.IsDataBound(h2, HeaderedContentControl.HeaderProperty)) h2.Header = T(s);
                });
            }

            if (fe is DataGrid dg)
            {
                foreach (var col in dg.Columns)
                    if (col.Header is string h) col.Header = T(h);
            }

            if (fe.ToolTip is string tt)
            {
                fe.ToolTip = T(tt);
                Watch(fe, FrameworkElement.ToolTipProperty, d =>
                {
                    var f = (FrameworkElement)d;
                    if (f.ToolTip is string s) f.ToolTip = T(s);
                });
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("Ошибка перевода элемента интерфейса", ex);
        }
    }
}

/// <summary>Диалоги сообщений с переводом текста: код вызывает их так же, как System.Windows.MessageBox.</summary>
public static class MessageBox
{
    public static MessageBoxResult Show(string text) =>
        System.Windows.MessageBox.Show(Loc.T(text));

    public static MessageBoxResult Show(string text, string caption) =>
        System.Windows.MessageBox.Show(Loc.T(text), Loc.T(caption));

    public static MessageBoxResult Show(string text, string caption, MessageBoxButton button) =>
        System.Windows.MessageBox.Show(Loc.T(text), Loc.T(caption), button);

    public static MessageBoxResult Show(string text, string caption, MessageBoxButton button, MessageBoxImage icon) =>
        System.Windows.MessageBox.Show(Loc.T(text), Loc.T(caption), button, icon);

    public static MessageBoxResult Show(string text, string caption, MessageBoxButton button, MessageBoxImage icon, MessageBoxResult def) =>
        System.Windows.MessageBox.Show(Loc.T(text), Loc.T(caption), button, icon, def);

    public static MessageBoxResult Show(Window owner, string text) =>
        System.Windows.MessageBox.Show(owner, Loc.T(text));

    public static MessageBoxResult Show(Window owner, string text, string caption) =>
        System.Windows.MessageBox.Show(owner, Loc.T(text), Loc.T(caption));

    public static MessageBoxResult Show(Window owner, string text, string caption, MessageBoxButton button) =>
        System.Windows.MessageBox.Show(owner, Loc.T(text), Loc.T(caption), button);

    public static MessageBoxResult Show(Window owner, string text, string caption, MessageBoxButton button, MessageBoxImage icon) =>
        System.Windows.MessageBox.Show(owner, Loc.T(text), Loc.T(caption), button, icon);

    public static MessageBoxResult Show(Window owner, string text, string caption, MessageBoxButton button, MessageBoxImage icon, MessageBoxResult def) =>
        System.Windows.MessageBox.Show(owner, Loc.T(text), Loc.T(caption), button, icon, def);
}
