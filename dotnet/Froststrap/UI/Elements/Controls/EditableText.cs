// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Froststrap.UI.Elements.Controls;

internal sealed class EditableText : Border, IDisposable
{
    internal static Cursor Cur { get; }
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<EditableText, string?>(nameof(Text), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<bool> EditOnDoubleTapProperty =
        AvaloniaProperty.Register<EditableText, bool>(nameof(EditOnDoubleTap));

    private readonly TextBlock display = new()
    {
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(6, 0),
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private TextBox? editor;

    static EditableText()
    {
        Cur = new Cursor(StandardCursorType.Ibeam);
        FocusableProperty.OverrideDefaultValue<EditableText>(true);
        BackgroundProperty.OverrideDefaultValue<EditableText>(Brushes.Transparent);
        CursorProperty.OverrideDefaultValue<EditableText>(Cur);
    }

    public EditableText()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        Child = display;
        UpdateForeground();
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public bool EditOnDoubleTap
    {
        get => GetValue(EditOnDoubleTapProperty);
        set => SetValue(EditOnDoubleTapProperty, value);
    }

    public event EventHandler<EditCommittedEventArgs>? Committed;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == TextProperty)
            display.Text = Text;
        else if (change.Property == IsEffectivelyEnabledProperty)
            UpdateForeground();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        if (!EditOnDoubleTap && editor is null && BeginEdit())
            e.Handled = true;
    }

    protected override void OnDoubleTapped(TappedEventArgs e)
    {
        base.OnDoubleTapped(e);

        if (EditOnDoubleTap && editor is null && BeginEdit())
            e.Handled = true;
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);

        if (e.NavigationMethod == NavigationMethod.Tab && !EditOnDoubleTap)
            BeginEdit();
    }

    private void UpdateForeground() =>
        display.Bind(TextBlock.ForegroundProperty,
            this.GetResourceObservable(IsEffectivelyEnabled ? "TextFillColorPrimaryBrush" : "TextFillColorDisabledBrush"));

    private bool BeginEdit()
    {
        if (editor is not null || !IsEffectivelyEnabled)
            return false;

        editor = new TextBox
        {
            Text = Text,
            Background = Brushes.Transparent,
            BorderThickness = default,
            Padding = new Thickness(6, 0),
            MinHeight = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center
        };

        editor.KeyDown += OnEditorKeyDown;
        editor.LostFocus += (_, _) => Commit();
        Child = editor;

        var focus = editor;
        Dispatcher.UIThread.Post(() =>
        {
            focus.Focus();
            focus.SelectAll();
        }, DispatcherPriority.Input);

        return true;
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Commit();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            EndEdit();
            e.Handled = true;
        }
    }

    private void Commit()
    {
        if (editor is null)
            return;

        string? oldText = Text;
        string? newText = editor.Text;
        EndEdit();

        if (newText == oldText)
            return;

        SetCurrentValue(TextProperty, newText);

        var args = new EditCommittedEventArgs(oldText, newText);
        Committed?.Invoke(this, args);

        if (args.Reject)
            SetCurrentValue(TextProperty, oldText);
    }

    private void EndEdit()
    {
        editor = null;
        Child = display;
    }

    public void Dispose() => Cur.Dispose();
}

internal sealed class EditCommittedEventArgs(string? oldText, string? newText) : EventArgs
{
    public string? OldText { get; } = oldText;

    public string? NewText { get; } = newText;

    public bool Reject { get; set; }
}
