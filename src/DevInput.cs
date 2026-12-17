#if DEV
using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using Playnite;
using Playnite.Input;
using Playnite.SDK;
using Playnite.SDK.Events;

namespace FullscreenEditMetadata
{
    /// <summary>
    /// Test build only: accepts simulated controller buttons on the named pipe "FullscreenEditMetadata.Dev"
    /// and feeds them through Playnite's own controller code, exactly as a real button press would go.
    /// Commands, one per line: a ControllerInput name (A, B, DPadDown...), "state", "edit GAMEID".
    /// </summary>
    public static class DevInput
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private static Thread thread;

        public static void EnsureStarted()
        {
            if (thread != null)
            {
                return;
            }

            thread = new Thread(Run) { IsBackground = true, Name = "FullscreenEditMetadata.Dev" };
            thread.Start();
            logger.Warn("FullscreenEditMetadata dev input pipe started.");
        }

        private static void Run()
        {
            while (true)
            {
                try
                {
                    using (var pipe = new NamedPipeServerStream("FullscreenEditMetadata.Dev", PipeDirection.InOut))
                    {
                        pipe.WaitForConnection();
                        var reader = new StreamReader(pipe, Encoding.UTF8);
                        var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            string reply;
                            try
                            {
                                reply = Execute(line.Trim());
                            }
                            catch (Exception e)
                            {
                                reply = "ERROR " + e;
                            }

                            writer.WriteLine(reply.Replace("\r", " ").Replace("\n", " | "));
                        }
                    }
                }
                catch (Exception e)
                {
                    logger.Error(e, "Dev pipe failed.");
                    Thread.Sleep(1000);
                }
            }
        }

        private static string Execute(string command)
        {
            var app = PlayniteApplication.Current;
            if (command.StartsWith("edit ", StringComparison.OrdinalIgnoreCase))
            {
                var id = Guid.Parse(command.Substring(5).Trim());
                Application.Current.Dispatcher.BeginInvoke(new Action(() => DesktopEditHost.EditGame(id, true)));
                Thread.Sleep(2500);
                return State();
            }

            if (command.Equals("state", StringComparison.OrdinalIgnoreCase))
            {
                return State();
            }

            ControllerInput button;
            if (!Enum.TryParse(command, true, out button))
            {
                return "unknown command";
            }

            Press(app.GameController, button, true);
            Thread.Sleep(60);
            Press(app.GameController, button, false);
            Thread.Sleep(400);
            return State();
        }

        private static void Press(GameControllerManager manager, ControllerInput button, bool pressed)
        {
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(GameControllerManager);
            type.GetMethod("SendControllerInput", flags).Invoke(manager, new object[] { button, pressed, null });
            var key = (uint)type.GetMethod("MapPadToKeyboard", flags).Invoke(manager, new object[] { button });
            type.GetMethod("SimulateKeyInput", flags).Invoke(manager, new object[] { key, pressed });
        }

        private static string State()
        {
            return (string)Application.Current.Dispatcher.Invoke(new Func<string>(() =>
            {
                Window active = null;
                foreach (Window w in Application.Current.Windows)
                {
                    if (w.IsActive) active = w;
                }

                return "window=" + (active == null ? "none" : active.GetType().Name + " '" + active.Title + "'")
                    + "; focus=" + ControllerNavigator.Describe(Keyboard.FocusedElement)
                    + "; ours=" + (Keyboard.FocusedElement is DependencyObject && ControllerNavigator.IsOurs((DependencyObject)Keyboard.FocusedElement))
                    + "; last=" + ControllerNavigator.LastAction
                    + "; viewer=" + ScreenshotViewer.State;
            }));
        }
    }
}
#endif
