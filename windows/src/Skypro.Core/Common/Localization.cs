using System;
using System.Globalization;
using Microsoft.Win32;

namespace Skypro.Core.Common
{
    public enum AppLanguageSetting
    {
        Auto = 0,
        Zh = 1,
        En = 2
    }

    public enum ResolvedLanguage
    {
        Zh = 0,
        En = 1
    }

    // Mirrors src/ui/Localization.swift with zero-allocation ASCII prefix check.
    public sealed class Localization
    {
        public static readonly Localization Shared = new Localization();
        private const string RegistryKeyPath = @"Software\Skypro";
        private const string RegistryValueName = "LanguageSetting";

        private AppLanguageSetting _setting;
        private ResolvedLanguage _lang;
        private ResolvedLanguage _systemLanguage;

        public event Action Changed;

        public AppLanguageSetting Setting
        {
            get { return _setting; }
        }

        public ResolvedLanguage Language
        {
            get { return _lang; }
        }

        public string SystemAutoLabel
        {
            get
            {
                if (_lang == ResolvedLanguage.Zh)
                {
                    return _systemLanguage == ResolvedLanguage.Zh ? "跟随系统（中文）" : "跟随系统（英文）";
                }
                return _systemLanguage == ResolvedLanguage.Zh ? "Auto (Chinese)" : "Auto (English)";
            }
        }

        public Localization()
        {
            string saved = ReadSavedSetting();
            _setting = ParseSetting(saved);
            _systemLanguage = DetectSystemLanguage(new string[] { CultureInfo.CurrentUICulture.Name });
            _lang = Resolve(_setting, _systemLanguage);
        }

        public Localization(string initialSetting, string[] preferredLanguages)
        {
            _setting = ParseSetting(initialSetting);
            _systemLanguage = DetectSystemLanguage(preferredLanguages);
            _lang = Resolve(_setting, _systemLanguage);
        }

        public static ResolvedLanguage DetectSystemLanguage(string[] languages)
        {
            if (languages != null)
            {
                for (int i = 0; i < languages.Length; i++)
                {
                    string code = languages[i];
                    if (string.IsNullOrEmpty(code) || code.Length < 2)
                    {
                        continue;
                    }
                    char c0 = AsciiLower(code[0]);
                    char c1 = AsciiLower(code[1]);
                    if (c0 == 'z' && c1 == 'h')
                    {
                        return ResolvedLanguage.Zh;
                    }
                    if (c0 == 'e' && c1 == 'n')
                    {
                        return ResolvedLanguage.En;
                    }
                }
            }
            return ResolvedLanguage.En;
        }

        public void SetLanguage(AppLanguageSetting next, bool persist)
        {
            ResolvedLanguage resolved = Resolve(next, _systemLanguage);
            bool changed = (_setting != next) || (_lang != resolved);
            _setting = next;
            _lang = resolved;
            if (persist)
            {
                SaveSetting(SettingToString(next));
            }
            if (changed && Changed != null)
            {
                Changed();
            }
        }

        public string S(string zh, string en)
        {
            return _lang == ResolvedLanguage.Zh ? zh : en;
        }

        private static char AsciiLower(char c)
        {
            return (c >= 'A' && c <= 'Z') ? (char)(c | 0x20) : c;
        }

        private static ResolvedLanguage Resolve(AppLanguageSetting setting, ResolvedLanguage system)
        {
            if (setting == AppLanguageSetting.Zh) return ResolvedLanguage.Zh;
            if (setting == AppLanguageSetting.En) return ResolvedLanguage.En;
            return system;
        }

        private static AppLanguageSetting ParseSetting(string s)
        {
            if (string.Equals(s, "zh", StringComparison.OrdinalIgnoreCase)) return AppLanguageSetting.Zh;
            if (string.Equals(s, "en", StringComparison.OrdinalIgnoreCase)) return AppLanguageSetting.En;
            return AppLanguageSetting.Auto;
        }

        private static string SettingToString(AppLanguageSetting s)
        {
            if (s == AppLanguageSetting.Zh) return "zh";
            if (s == AppLanguageSetting.En) return "en";
            return "auto";
        }

        private static string ReadSavedSetting()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryKeyPath, false))
                {
                    if (key != null)
                    {
                        object val = key.GetValue(RegistryValueName);
                        if (val is string)
                        {
                            return (string)val;
                        }
                    }
                }
            }
            catch
            {
            }
            return "auto";
        }

        private static void SaveSetting(string value)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryKeyPath))
                {
                    if (key != null)
                    {
                        key.SetValue(RegistryValueName, value, RegistryValueKind.String);
                    }
                }
            }
            catch
            {
            }
        }
    }
}
