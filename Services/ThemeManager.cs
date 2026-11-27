using System;
using System.Linq;
using System.Windows;

namespace DeskTodo.Services
{
    public enum AppTheme
    {
        Dark,
        Light
    }

    public static class ThemeManager
    {
        public static AppTheme Current { get; private set; } = AppTheme.Dark;

        public static AppTheme Parse(string? value) =>
            string.Equals(value, nameof(AppTheme.Light), StringComparison.OrdinalIgnoreCase)
                ? AppTheme.Light
                : AppTheme.Dark;

        /// <summary>替换应用级主题资源字典，界面通过 DynamicResource 自动刷新。</summary>
        public static void Apply(AppTheme theme)
        {
            var app = Application.Current;
            if (app == null)
            {
                Current = theme;
                return;
            }

            var dictionaries = app.Resources.MergedDictionaries;
            var existing = dictionaries.FirstOrDefault(IsThemeDictionary);
            var dictionary = new ResourceDictionary
            {
                Source = new Uri(
                    theme == AppTheme.Light ? "Themes/Light.xaml" : "Themes/Dark.xaml",
                    UriKind.Relative)
            };

            if (existing != null)
            {
                var index = dictionaries.IndexOf(existing);
                dictionaries.RemoveAt(index);
                dictionaries.Insert(index, dictionary);
            }
            else
            {
                dictionaries.Add(dictionary);
            }

            Current = theme;
        }

        public static bool IsDark => Current == AppTheme.Dark;

        private static bool IsThemeDictionary(ResourceDictionary dictionary)
        {
            var source = dictionary.Source?.OriginalString ?? "";
            return source.EndsWith("Themes/Dark.xaml", StringComparison.OrdinalIgnoreCase)
                || source.EndsWith("Themes/Light.xaml", StringComparison.OrdinalIgnoreCase);
        }
    }
}