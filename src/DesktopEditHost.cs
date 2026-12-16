using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Windows;
using Playnite;
using Playnite.Controls;
using Playnite.DesktopApp;
using Playnite.DesktopApp.ViewModels;
using Playnite.DesktopApp.Windows;
using Playnite.SDK;
using Playnite.SDK.Models;
using Playnite.Windows;

namespace FullscreenEditMetadata
{
    /// <summary>
    /// Opens Playnite's desktop "Edit game" dialog inside the fullscreen app process.
    /// </summary>
    public static class DesktopEditHost
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private static readonly Assembly desktopAssembly = typeof(GameEditWindow).Assembly;
        private static ResourceDictionary theme;
        private static string themeKey;
        private static bool handlerRegistered;
        private static int activeDialogs;

        public static ResourceDictionary Theme
        {
            get { return theme; }
        }

        /// <summary>
        /// Whether the last EditGame call got as far as creating the edit window.
        /// </summary>
        public static bool WindowCreated { get; private set; }

        public static string DefaultThemeDir
        {
            get { return Path.Combine(Path.GetDirectoryName(desktopAssembly.Location), "Themes", "Desktop", "Default"); }
        }

        public static void EditGame(Guid gameId, bool useCustomTheme)
        {
            WindowCreated = false;
            var app = PlayniteApplication.Current;
            var game = app.Database.Games.Get(gameId);
            if (game == null)
            {
                return;
            }

            var customDir = useCustomTheme ? GetCustomThemeDir(app.AppSettings.Theme) : null;
            PrepareTheme(DefaultThemeDir, customDir);
            RegisterWindowHandler();

            // Lowest priority in app resources: windows the editor opens by itself (metadata comparison,
            // image search, message boxes) can resolve desktop resources while parsing their XAML,
            // while fullscreen keeps its own values for every key it defines.
            var appDictionaries = Application.Current.Resources.MergedDictionaries;
            var loadedTheme = theme;
            appDictionaries.Insert(0, loadedTheme);
            activeDialogs++;
            // Fullscreen Playnite leaves some dialogs unimplemented (ChooseItemWithSearch throws), but metadata
            // plugins such as IGDB need them. Give every plugin's API desktop versions of those while the editor is open.
            var dialogs = new EditorDialogs(app.Dialogs, new DesktopDialogs());
            var swapped = SwapPluginDialogs(app, dialogs);
#if DEV
            DevInput.EnsureStarted();
#endif
            ControllerNavigator.Begin(app.Dialogs);
            try
            {
                var model = new GameEditViewModel(
                    game,
                    app.Database,
                    new DesktopGameEditWindowFactory(),
                    dialogs,
                    new ResourceProvider(),
                    app.Extensions,
                    app.AppSettings);
                model.OpenView();
            }
            finally
            {
                ControllerNavigator.End();
                RestorePluginDialogs(swapped);
                activeDialogs--;
                appDictionaries.Remove(loadedTheme);
            }
        }

        private static readonly FieldInfo apiDialogsField = typeof(Playnite.API.PlayniteAPI).GetField(
            "<Dialogs>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo pluginApiField = typeof(Playnite.SDK.Plugins.Plugin).GetField(
            "PlayniteApi", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static Dictionary<object, object> SwapPluginDialogs(PlayniteApplication app, IDialogsFactory replacement)
        {
            var swapped = new Dictionary<object, object>();
            if (apiDialogsField == null || pluginApiField == null)
            {
                logger.Warn("Can't find plugin API dialogs fields, leaving plugin dialogs unchanged.");
                return swapped;
            }

            var apis = new List<object>();
            apis.Add(app.PlayniteApiGlobal);
            try
            {
                foreach (var plugin in app.PlayniteApiGlobal.Addons.Plugins)
                {
                    apis.Add(pluginApiField.GetValue(plugin));
                }
            }
            catch (Exception e)
            {
                logger.Warn(e, "Failed to enumerate plugins.");
            }

            foreach (var api in apis)
            {
                if (api == null || !(api is Playnite.API.PlayniteAPI) || swapped.ContainsKey(api))
                {
                    continue;
                }

                try
                {
                    var current = apiDialogsField.GetValue(api);
                    if (current is EditorDialogs)
                    {
                        continue;
                    }

                    swapped[api] = current;
                    apiDialogsField.SetValue(api, replacement);
                }
                catch (Exception e)
                {
                    logger.Warn(e, "Failed to replace plugin dialogs.");
                }
            }

            return swapped;
        }

        private static void RestorePluginDialogs(Dictionary<object, object> swapped)
        {
            foreach (var pair in swapped)
            {
                try
                {
                    apiDialogsField.SetValue(pair.Key, pair.Value);
                }
                catch (Exception e)
                {
                    logger.Error(e, "Failed to restore plugin dialogs.");
                }
            }
        }

        public static void PrepareTheme(string defaultDir, string customDir)
        {
            var key = defaultDir + "|" + customDir;
            if (theme != null && themeKey == key)
            {
                return;
            }

            // XAML xmlns URIs (like the MathConverter one) only resolve against already loaded assemblies.
            try
            {
                Assembly.Load("MathConverter");
            }
            catch (Exception e)
            {
                logger.Warn(e, "Failed to load MathConverter assembly.");
            }

            var files = DesktopThemeLoader.GetThemeFiles(desktopAssembly.Location);
            var globals = Path.Combine(Path.GetDirectoryName(desktopAssembly.Location), "Templates", "Themes", "Desktop", "GlobalResources.xaml");
            theme = DesktopThemeLoader.Build(globals, defaultDir, customDir, files,
                (path, e) => logger.Warn(e, "Failed to load desktop theme file " + path));
            themeKey = key;
        }

        private static string GetCustomThemeDir(string themeId)
        {
            try
            {
                var manifest = ThemeManager.GetAvailableThemes(ApplicationMode.Desktop).FirstOrDefault(a => a.Id == themeId);
                if (manifest == null || !manifest.IsCompatible || string.IsNullOrEmpty(manifest.DirectoryPath))
                {
                    return null;
                }

                var dir = Path.GetFullPath(manifest.DirectoryPath).TrimEnd('\\');
                if (string.Equals(dir, Path.GetFullPath(DefaultThemeDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                return dir;
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to find desktop theme " + themeId);
                return null;
            }
        }

        public static WindowBase CreateEditWindow()
        {
            var type = typeof(GameEditWindow);
            GameEditWindow window = null;
            try
            {
                // Run the constructor with InitializeComponent turned into a no-op, attach the desktop theme,
                // then load the XAML: its StaticResource references resolve against the desktop theme.
                window = (GameEditWindow)FormatterServices.GetUninitializedObject(type);
                var contentLoaded = type.GetField("_contentLoaded", BindingFlags.Instance | BindingFlags.NonPublic);
                contentLoaded.SetValue(window, true);
                type.GetConstructor(Type.EmptyTypes).Invoke(window, null);
                ApplyDesktopTheme(window);
                contentLoaded.SetValue(window, false);
                window.InitializeComponent();
                WindowCreated = true;
                return window;
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to create themed edit window, using standard construction.");
                try
                {
                    if (window != null)
                    {
                        window.Close();
                    }
                }
                catch
                {
                }

                var fallback = new GameEditWindow();
                ApplyDesktopTheme(fallback);
                WindowCreated = true;
                return fallback;
            }
        }

        public static void ApplyDesktopTheme(WindowBase window)
        {
            if (theme == null)
            {
                return;
            }

            if (!window.Resources.MergedDictionaries.Contains(theme))
            {
                window.Resources.MergedDictionaries.Add(theme);
            }

            // WindowBase picks its style from the application resources (the fullscreen theme).
            var appStyle = Application.Current.TryFindResource(typeof(WindowBase));
            if (window.Style == null || ReferenceEquals(window.Style, appStyle))
            {
                var desktopStyle = theme[typeof(WindowBase)] as Style;
                if (desktopStyle != null)
                {
                    window.Style = desktopStyle;
                }
            }

            // Fullscreen windows can be made mouse-transparent by the "hide mouse cursor" setting.
            window.IsHitTestVisible = true;
        }

        private static void RegisterWindowHandler()
        {
            if (handlerRegistered)
            {
                return;
            }

            EventManager.RegisterClassHandler(typeof(WindowBase), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindowLoaded), true);
            handlerRegistered = true;
        }

        private static void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            if (activeDialogs <= 0)
            {
                return;
            }

            var window = sender as WindowBase;
            if (window == null || !ReferenceEquals(e.OriginalSource, window) || window.GetType().Assembly != desktopAssembly)
            {
                return;
            }

            ApplyDesktopTheme(window);
        }
    }

    public class DesktopGameEditWindowFactory : WindowFactory
    {
        public override WindowBase CreateNewWindowInstance()
        {
            return DesktopEditHost.CreateEditWindow();
        }
    }
}
