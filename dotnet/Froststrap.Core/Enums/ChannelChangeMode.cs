// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

namespace Froststrap.Enums
{
    internal enum ChannelChangeMode
    {
        [EnumName(FromTranslation = "Menu.Channel.ChangeAction.Automatic")]
        Automatic,

        [EnumName(FromTranslation = "Menu.Channel.ChangeAction.Prompt")]
        Prompt,

        [EnumName(FromTranslation = "Menu.Channel.ChangeAction.Ignore")]
        Ignore
    }
}