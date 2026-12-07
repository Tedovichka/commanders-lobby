using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;

namespace Lobby.Client.Services;

public enum UiLanguage
{
    English,
}

/// <summary>
/// The language of the client and its texts, by key, from <see cref="Strings"/>. English unless the
/// player chose another one. A change of the language shows at once: the texts of the views follow
/// <see cref="Revision"/>, and the view models raise their properties anew.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    private readonly List<WeakReference<ViewModels.ViewModelBase>> _viewModels = new();
    private int _sweepAt = 256;

    private Loc()
    {
    }

    public static Loc Instance { get; } = new();

    public UiLanguage Language { get; private set; } = UiLanguage.English;

    /// <summary>Changes with the language; the bindings of <see cref="TrExtension"/> follow it.</summary>
    public int Revision { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The settings name of a language, as AppSettings keeps it.</summary>
    public static string Code(UiLanguage language) => "en";

    public static UiLanguage FromCode(string? code) => UiLanguage.English;

    /// <summary>The text of the key in the language of the client.</summary>
    public static string T(string key) => Strings.Get(Instance.Language, key);

    /// <summary>The text of a key that may be missing, like the error codes of the lobby service.</summary>
    public static bool TryT(string key, [NotNullWhen(true)] out string? text) => Strings.TryGet(Instance.Language, key, out text);

    /// <summary>The text of the key with its {0}, {1}... filled in.</summary>
    public static string F(string key, params object?[] args) => string.Format(CultureInfo.InvariantCulture, T(key), args);

    /// <summary>
    /// A counted noun with {0} the count. The text of the key holds its forms by "|": one and many.
    /// </summary>
    public static string Count(string key, int count)
    {
        string[] forms = T(key).Split('|');
        int form = count == 1 ? 0 : 1;
        return string.Format(CultureInfo.InvariantCulture, forms[Math.Min(form, forms.Length - 1)], count);
    }

    public void SetLanguage(UiLanguage language)
    {
        if (language == Language)
            return;
        Language = language;
        ++Revision;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Revision)));
        List<WeakReference<ViewModels.ViewModelBase>> tracked;
        lock (_viewModels)
            tracked = _viewModels.ToList();
        foreach (WeakReference<ViewModels.ViewModelBase> reference in tracked)
        {
            if (reference.TryGetTarget(out ViewModels.ViewModelBase? viewModel))
                viewModel.OnLanguageChanged();
        }
    }

    /// <summary>A view model that shows texts of its own, which it computes again when the language changes.</summary>
    internal void Track(ViewModels.ViewModelBase viewModel)
    {
        lock (_viewModels)
        {
            // The view models that are gone leave now and then, as the list doubles.
            if (_viewModels.Count >= _sweepAt)
            {
                _viewModels.RemoveAll(reference => !reference.TryGetTarget(out _));
                _sweepAt = Math.Max(256, _viewModels.Count * 2);
            }
            _viewModels.Add(new WeakReference<ViewModels.ViewModelBase>(viewModel));
        }
    }
}

/// <summary>
/// A text of the client in XAML, in the language of the client: <c>Text="{l:Tr Login.Title}"</c>.
/// </summary>
public sealed class TrExtension : MarkupExtension
{
    public TrExtension(string key)
    {
        Key = key;
    }

    public string Key { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding(nameof(Loc.Revision))
        {
            Source = Loc.Instance,
            Mode = BindingMode.OneWay,
            Converter = TrConverter.Instance,
            ConverterParameter = Key,
        };

    private sealed class TrConverter : IValueConverter
    {
        public static readonly TrConverter Instance = new();

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Loc.T(parameter as string ?? "");

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
