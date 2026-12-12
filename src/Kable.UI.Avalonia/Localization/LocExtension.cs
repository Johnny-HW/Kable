using System;
using System.Globalization;
using Avalonia;
using Avalonia.Markup.Xaml;
using CommunityToolkit.Mvvm.ComponentModel;
using Kable.Localization;
using Kable.UI.Avalonia.Services;

namespace Kable.UI.Avalonia.Localization;

public sealed class LocExtension : MarkupExtension
{
    public string Key { get; set; }

    public LocExtension(string key)
    {
        Key = key ?? string.Empty;
    }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        return new LocKeyObservable(Key).ToBinding();
    }
}

public sealed class TranslationManager : ObservableObject
{
    public static TranslationManager Instance { get; } = new();

    public CultureInfo CurrentCulture => KableLocalizer.Instance.CurrentCulture;

    private TranslationManager()
    {
        KableLocalizer.Instance.CultureChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(CurrentCulture));
        };
    }

    public void ChangeCulture(CultureInfo culture)
    {
        KableLocalizer.Instance.SetCulture(culture);
    }

    public string Resolve(string key)
    {
        return KableLocalizer.Instance.GetString(key);
    }
}

internal sealed class LocKeyObservable : IObservable<object?>
{
    private readonly string _key;

    public LocKeyObservable(string key)
    {
        _key = key;
    }

    public IDisposable Subscribe(IObserver<object?> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        observer.OnNext(TranslationManager.Instance.Resolve(_key));
        return new Subscription(_key, observer);
    }

    private sealed class Subscription : IDisposable
    {
        private readonly string _key;
        private readonly IObserver<object?> _observer;

        public Subscription(string key, IObserver<object?> observer)
        {
            _key = key;
            _observer = observer;
            KableLocalizer.Instance.CultureChanged += OnCultureChanged;
        }

        private void OnCultureChanged(object? sender, CultureInfo e)
        {
            AvaloniaDispatcherHelper.DispatchOrRun(null, () =>
            {
                _observer.OnNext(TranslationManager.Instance.Resolve(_key));
            });
        }

        public void Dispose()
        {
            KableLocalizer.Instance.CultureChanged -= OnCultureChanged;
        }
    }
}
