// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;

namespace Froststrap.UI.Localisation;

sealed class TrExtension : MarkupExtension
{
    public TrExtension() { }

    public TrExtension(string key) => Key = key;

    public string Key { get; set; } = "";

    public string? Args { get; set; }

    public string? Template { get; set; }

    [AssignBinding]
    public BindingBase? Value { get; set; }

    public static BindingBase Binding(string key) => new LocalizedString(key, null, null).ToBinding();

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var text = new LocalizedString(Key, Args, Template).ToBinding();

        if (Value is null)
            return text;

        return new MultiBinding
        {
            Bindings = { text, Value },
            Converter = new FuncMultiValueConverter<object?, string>(values =>
            {
                var list = values.ToList();
                return string.Format(CultureInfo.CurrentCulture, list[0] as string ?? "", list[1]);
            })
        };
    }
}

sealed class LocalizedString : IObservable<string>, ILanguageAware
{
    readonly string key;
    readonly string? args;
    readonly string? template;
    readonly List<IObserver<string>> observers = [];

    public LocalizedString(string key, string? args, string? template)
    {
        this.key = key;
        this.args = args;
        this.template = template;

        LanguageObservers.Track(this);
    }

    string Value
    {
        get
        {
            string value = Localizer.Get(key);

            if (args is not null)
                value = string.Format(CultureInfo.CurrentCulture, value, (object[])args.Split('|'));

            if (template is not null)
                value = string.Format(CultureInfo.CurrentCulture, template, value);

            return value;
        }
    }

    public IDisposable Subscribe(IObserver<string> observer)
    {
        observers.Add(observer);
        observer.OnNext(Value);
        return new Unsubscriber(this, observer);
    }

    public void OnLanguageChanged()
    {
        if (observers.Count == 0)
            return;

        string value = Value;

        foreach (var observer in observers.ToArray())
            observer.OnNext(value);
    }

    sealed class Unsubscriber(LocalizedString owner, IObserver<string> observer) : IDisposable
    {
        public void Dispose() => owner.observers.Remove(observer);
    }
}
