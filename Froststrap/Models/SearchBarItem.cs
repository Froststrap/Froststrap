// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using LucideAvalonia.Enum;

namespace Froststrap.Models
{
    internal sealed class SearchBarItem
    {
        public string DisplayName { get; set; } = string.Empty;
        public string Tag { get; set; } = string.Empty;
        public Action? NavigateAction { get; set; }
        public string? PageTag { get; set; }
        public string? PageTitle { get; set; }
        public string? Category { get; set; }
        public string? Description { get; set; }
        public string? ParentSectionName { get; set; }
        public LucideIconNames? IconSymbol { get; set; }
        public LucideIconNames PageIcon => IconSymbol ?? LucideIconNames.CircleQuestionMark;
        public string? PageName { get; set; }
        public override string ToString() => DisplayName;
    }
}
