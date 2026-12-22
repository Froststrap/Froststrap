// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

namespace Froststrap.Localisation
{
    public interface ILanguageAware
    {
        void OnLanguageChanged();
    }

    public static class LanguageObservers
    {
        private static readonly List<WeakReference<ILanguageAware>> Observers = [];
        private static int _purgeAt = 64;

        public static void Track(ILanguageAware observer)
        {
            lock (Observers)
            {
                if (Observers.Count >= _purgeAt)
                {
                    Observers.RemoveAll(x => !x.TryGetTarget(out _));
                    _purgeAt = Math.Max(64, Observers.Count * 2);
                }

                Observers.Add(new WeakReference<ILanguageAware>(observer));
            }
        }

        public static void Notify()
        {
            List<ILanguageAware> live = [];

            lock (Observers)
            {
                Observers.RemoveAll(x => !x.TryGetTarget(out _));

                foreach (var reference in Observers)
                {
                    if (reference.TryGetTarget(out var observer))
                        live.Add(observer);
                }
            }

            foreach (var observer in live)
                observer.OnLanguageChanged();
        }
    }
}
