using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Playnite.SDK;
using Playnite.SDK.Plugins;

namespace FullscreenEditMetadata
{
    public class FullscreenEditMetadataPlugin : GenericPlugin
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private static readonly Guid pluginId = Guid.Parse("4f3c2a7e-9d1b-4c6e-8a5f-2b7d9e1c3a60");

        public override Guid Id
        {
            get { return pluginId; }
        }

        public FullscreenEditMetadataPlugin(IPlayniteAPI api) : base(api)
        {
            Properties = new GenericPluginProperties { HasSettings = false };
        }

        public override void OnApplicationStarted(Playnite.SDK.Events.OnApplicationStartedEventArgs args)
        {
            if (PlayniteApi.ApplicationInfo.Mode != ApplicationMode.Fullscreen)
            {
                return;
            }

            try
            {
                // Full-screen screenshot viewer: A on a screenshot thumbnail opens it.
                GetHostType().Assembly.GetType("FullscreenEditMetadata.ScreenshotViewer", true)
                    .GetMethod("Install", BindingFlags.Public | BindingFlags.Static)
                    .Invoke(null, null);
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to set up the screenshot viewer.");
            }
        }

        public override IEnumerable<GameMenuItem> GetGameMenuItems(GetGameMenuItemsArgs args)
        {
            if (PlayniteApi.ApplicationInfo.Mode != ApplicationMode.Fullscreen || args.Games == null || args.Games.Count != 1)
            {
                yield break;
            }

            yield return new GameMenuItem
            {
                Description = "Edit game metadata...",
                Action = a => OpenEditor(a.Games[0].Id)
            };
        }

        private void OpenEditor(Guid gameId)
        {
            try
            {
                OpenEditorWithTheme(gameId, true);
            }
            catch (Exception e)
            {
                if (WindowWasCreated())
                {
                    logger.Error(e, "Edit game dialog failed.");
                    PlayniteApi.Dialogs.ShowErrorMessage("Edit game dialog failed:\n" + e.Message, "Fullscreen Edit Metadata");
                    return;
                }

                logger.Error(e, "Edit dialog failed with the custom desktop theme, retrying with the default one.");
                try
                {
                    OpenEditorWithTheme(gameId, false);
                }
                catch (Exception e2)
                {
                    logger.Error(e2, "Failed to open the edit game dialog.");
                    PlayniteApi.Dialogs.ShowErrorMessage("Failed to open the edit game dialog:\n" + e2.Message, "Fullscreen Edit Metadata");
                }
            }
        }

        // Playnite refuses plugins that reference its internal assemblies, so everything that
        // touches Playnite.dll / Playnite.DesktopApp lives in a helper assembly loaded on demand.
        private const string HostAssemblyFile = "FullscreenEditMetadata.Host.dll";
        private const string HostTypeName = "FullscreenEditMetadata.DesktopEditHost";
        private static Type hostType;

        private static Type GetHostType()
        {
            if (hostType == null)
            {
                var dir = Path.GetDirectoryName(typeof(FullscreenEditMetadataPlugin).Assembly.Location);
                var asm = Assembly.LoadFrom(Path.Combine(dir, HostAssemblyFile));
                hostType = asm.GetType(HostTypeName, true);
            }

            return hostType;
        }

        private static void OpenEditorWithTheme(Guid gameId, bool useCustomTheme)
        {
            try
            {
                GetHostType().GetMethod("EditGame", BindingFlags.Public | BindingFlags.Static)
                    .Invoke(null, new object[] { gameId, useCustomTheme });
            }
            catch (TargetInvocationException e)
            {
                if (e.InnerException != null)
                {
                    ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                }

                throw;
            }
        }

        private static bool WindowWasCreated()
        {
            try
            {
                return (bool)GetHostType().GetProperty("WindowCreated", BindingFlags.Public | BindingFlags.Static).GetValue(null, null);
            }
            catch
            {
                return false;
            }
        }
    }
}
