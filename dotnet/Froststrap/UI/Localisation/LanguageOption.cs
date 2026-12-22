// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

namespace Froststrap.UI.Localisation;

/// <summary>A language picker entry. The same objects are kept across language changes so the selection survives.</summary>
sealed class LanguageOption(string identifier) : NotifyPropertyChangedViewModel
{
    public static IReadOnlyList<LanguageOption> All { get; } =
    [
        new(Locale.SystemDefault),
        new("en-US"),
        .. Locale.SupportedLocales
            .Where(x => x.Key is not Locale.SystemDefault and not "en-US")
            .OrderBy(x => x.Value, StringComparer.InvariantCulture)
            .Select(x => new LanguageOption(x.Key))
    ];

    public string Identifier => identifier;

    public string Name => identifier == Locale.SystemDefault ? Strings.Common_SystemDefault : Locale.SupportedLocales[identifier];

    protected override string[] LocalizedProperties => [nameof(Name)];

    public static LanguageOption Find(string identifier) => All.FirstOrDefault(x => x.Identifier == identifier) ?? All[0];
}
