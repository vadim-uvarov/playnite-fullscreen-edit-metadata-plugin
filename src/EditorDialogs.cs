using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using Playnite.SDK;

namespace FullscreenEditMetadata
{
    /// <summary>
    /// Fullscreen dialogs, except where fullscreen Playnite has no implementation:
    /// those calls go to Playnite's desktop dialogs instead.
    /// </summary>
    public class EditorDialogs : IDialogsFactory
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private readonly IDialogsFactory main;
        private readonly IDialogsFactory desktop;

        public EditorDialogs(IDialogsFactory main, IDialogsFactory desktop)
        {
            this.main = main;
            this.desktop = desktop;
        }

        private T WithFallback<T>(Func<IDialogsFactory, T> call)
        {
            try
            {
                return call(main);
            }
            catch (NotImplementedException)
            {
                logger.Debug("Fullscreen dialog not implemented, using desktop dialog.");
                return call(desktop);
            }
        }

        // Fullscreen Playnite throws NotImplementedException for this one: metadata plugins use it to search for a game.
        public GenericItemOption ChooseItemWithSearch(List<GenericItemOption> items, Func<string, List<GenericItemOption>> searchFunction, string defaultSearch = null, string caption = null)
        {
            return desktop.ChooseItemWithSearch(items, searchFunction, defaultSearch, caption);
        }

        public ImageFileOption ChooseImageFile(List<ImageFileOption> files, string caption = null, double itemWidth = 240, double itemHeight = 180)
        {
            return desktop.ChooseImageFile(files, caption, itemWidth, itemHeight);
        }

        public MessageBoxResult ShowErrorMessage(string messageBoxText) { return main.ShowErrorMessage(messageBoxText); }
        public MessageBoxResult ShowErrorMessage(string messageBoxText, string caption) { return main.ShowErrorMessage(messageBoxText, caption); }
        public MessageBoxResult ShowMessage(string messageBoxText, string caption, MessageBoxButton button, MessageBoxImage icon) { return main.ShowMessage(messageBoxText, caption, button, icon); }
        public MessageBoxResult ShowMessage(string messageBoxText, string caption, MessageBoxButton button) { return main.ShowMessage(messageBoxText, caption, button); }
        public MessageBoxResult ShowMessage(string messageBoxText, string caption) { return main.ShowMessage(messageBoxText, caption); }
        public MessageBoxResult ShowMessage(string messageBoxText) { return main.ShowMessage(messageBoxText); }
        public MessageBoxOption ShowMessage(string messageBoxText, string caption, MessageBoxImage icon, List<MessageBoxOption> options) { return WithFallback(d => d.ShowMessage(messageBoxText, caption, icon, options)); }
        public string SelectFolder() { return WithFallback(d => d.SelectFolder()); }
        public string SelectFolder(string initialDir) { return WithFallback(d => d.SelectFolder(initialDir)); }
        public string SelectFile(string filter) { return WithFallback(d => d.SelectFile(filter)); }
        public string SelectFile(string filter, string initialDir) { return WithFallback(d => d.SelectFile(filter, initialDir)); }
        public List<string> SelectFiles(string filter) { return WithFallback(d => d.SelectFiles(filter)); }
        public List<string> SelectFiles(string filter, string initialDir) { return WithFallback(d => d.SelectFiles(filter, initialDir)); }
        public string SelectIconFile() { return WithFallback(d => d.SelectIconFile()); }
        public string SelectIconFile(string initialDir) { return WithFallback(d => d.SelectIconFile(initialDir)); }
        public string SelectImagefile() { return WithFallback(d => d.SelectImagefile()); }
        public string SelectImagefile(string initialDir) { return WithFallback(d => d.SelectImagefile(initialDir)); }
        public string SaveFile(string filter) { return WithFallback(d => d.SaveFile(filter)); }
        public string SaveFile(string filter, string initialDir) { return WithFallback(d => d.SaveFile(filter, initialDir)); }
        public string SaveFile(string filter, bool promptOverwrite) { return WithFallback(d => d.SaveFile(filter, promptOverwrite)); }
        public string SaveFile(string filter, bool promptOverwrite, string initialDir) { return WithFallback(d => d.SaveFile(filter, promptOverwrite, initialDir)); }
        public StringSelectionDialogResult SelectString(string messageBoxText, string caption, string defaultInput) { return WithFallback(d => d.SelectString(messageBoxText, caption, defaultInput)); }
        public StringSelectionDialogResult SelectString(string messageBoxText, string caption, string defaultInput, List<MessageBoxToggle> options) { return WithFallback(d => d.SelectString(messageBoxText, caption, defaultInput, options)); }
        public void ShowSelectableString(string messageBoxText, string caption, string defaultInput) { WithFallback<object>(d => { d.ShowSelectableString(messageBoxText, caption, defaultInput); return null; }); }
        public GlobalProgressResult ActivateGlobalProgress(Action<GlobalProgressActionArgs> progresAction, GlobalProgressOptions progressOptions) { return main.ActivateGlobalProgress(progresAction, progressOptions); }
        public GlobalProgressResult ActivateGlobalProgress(Func<GlobalProgressActionArgs, Task> progresAction, GlobalProgressOptions progressOptions) { return main.ActivateGlobalProgress(progresAction, progressOptions); }
        public Window CreateWindow(WindowCreationOptions options) { return main.CreateWindow(options); }
        public Window GetCurrentAppWindow() { return main.GetCurrentAppWindow(); }
    }
}
