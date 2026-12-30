// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

namespace Froststrap.Integrations.AccountManager
{
    internal interface IQuickSignInListener
    {
        void StartNewSignIn(string code);
        void UpdateStatus(string status, string? accountName = null);
        void CompleteSignIn();
    }
}
