using System.ComponentModel;
using Avalonia.Data;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.MarkupExtensions;

namespace Attoy.App.Services;

/// <summary>Observable localizer used by <see cref="LocExtension"/> for live language switching in XAML.</summary>
public sealed class LocalizationManager : INotifyPropertyChanged
{
    public static LocalizationManager Instance { get; } = new();

    private LocalizationManager() { }

    public string CurrentLanguage => Localization.CurrentLanguage;
    public string this[string key] => Localization.T(Localization.CurrentLanguage, key, key);

    public event PropertyChangedEventHandler? PropertyChanged;

    public void SetLanguage(string? language)
    {
        var normalized = Localization.Normalize(language);
        if (Localization.CurrentLanguage == normalized) return;
        Localization.SetCurrentLanguage(normalized);
        void Notify()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentLanguage)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        }
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Notify();
        else Avalonia.Threading.Dispatcher.UIThread.Post(Notify);
    }
}

public sealed class LocExtension : MarkupExtension
{
    public LocExtension() { }
    public LocExtension(string key) => Key = key;

    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new ReflectionBindingExtension($"[{Key}]")
        {
            Source = LocalizationManager.Instance,
            Mode = BindingMode.OneWay,
        };
        return binding.ProvideValue(serviceProvider);
    }
}
