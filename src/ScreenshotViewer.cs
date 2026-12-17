using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Playnite.Input;
using Playnite.SDK;
using Playnite.SDK.Events;

namespace FullscreenEditMetadata
{
    /// <summary>
    /// Full-screen screenshot viewer for fullscreen mode. Pressing A (or Enter, or double-clicking) on a screenshot
    /// thumbnail opens it; Left/Right and LB/RB switch screenshots, A or B closes it. A thumbnail is any list item
    /// whose data has a DisplayPath property (Screenshot Utilities' screenshot items), so it doesn't depend on the theme.
    /// </summary>
    public static class ScreenshotViewer
    {
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;

        private static readonly ILogger logger = LogManager.GetLogger();
        private static bool installed;
        private static ViewerWindow viewer;

        public static void Install()
        {
            if (installed)
            {
                return;
            }

            installed = true;
            InputManager.Current.PreProcessInput += OnPreProcessInput;
            // Fullscreen handles mouse clicks on list items itself, so Control.MouseDoubleClick never arrives;
            // the tunnelling PreviewMouseLeftButtonDown (with ClickCount 2) comes first and always does.
            EventManager.RegisterClassHandler(typeof(ListBoxItem), UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnThumbnailDoubleClick), true);
            EventManager.RegisterClassHandler(typeof(ListBoxItem), UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnThumbnailKeyDown));
#if DEV
            DevInput.EnsureStarted();
#endif
        }

        /// <summary>
        /// For diagnostics: "closed" or "3/12".
        /// </summary>
        public static string State
        {
            get { return viewer == null ? "closed" : (viewer.Index + 1) + "/" + viewer.Count; }
        }

        private static void OnPreProcessInput(object sender, PreProcessInputEventArgs e)
        {
            var input = e.StagingItem.Input as GameControllerInputEventArgs;
            if (input == null)
            {
                return;
            }

            if (viewer != null)
            {
                // The viewer owns the controller while it's open; nothing reaches the view behind it.
                e.Cancel();
                if (input.ButtonState == ControllerInputState.Pressed)
                {
                    var button = input.Button;
                    var current = viewer;
                    current.Dispatcher.BeginInvoke(new Action(() => current.HandleButton(button)), DispatcherPriority.Input);
                }

                return;
            }

            if (input.ButtonState != ControllerInputState.Pressed || input.Button != GameControllerGesture.ConfirmationBinding)
            {
                return;
            }

            var item = Keyboard.FocusedElement as ListBoxItem;
            if (item == null || !IsScreenshotItem(item))
            {
                return;
            }

            e.Cancel();
            item.Dispatcher.BeginInvoke(new Action(() => Open(item)), DispatcherPriority.Input);
        }

        private static void OnThumbnailDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var item = sender as ListBoxItem;
            if (e.ClickCount == 2 && viewer == null && item != null && IsScreenshotItem(item))
            {
                e.Handled = true;
                // Open after the click has been processed, so the second mouse-up doesn't land in the new window.
                item.Dispatcher.BeginInvoke(new Action(() => Open(item)), DispatcherPriority.Input);
            }
        }

        private static void OnThumbnailKeyDown(object sender, KeyEventArgs e)
        {
            var item = sender as ListBoxItem;
            if (viewer == null && e.Key == Key.Enter && item != null && ReferenceEquals(e.OriginalSource, item) && IsScreenshotItem(item))
            {
                e.Handled = true;
                Open(item);
            }
        }

        private static bool IsScreenshotItem(ListBoxItem item)
        {
            return ItemsControl.ItemsControlFromItemContainer(item) is ListBox
                && GetImagePath(item.DataContext) != null;
        }

        private static object GetImagePath(object screenshot)
        {
            if (screenshot == null)
            {
                return null;
            }

            var property = screenshot.GetType().GetProperty("DisplayPath", BindingFlags.Instance | BindingFlags.Public);
            return property == null ? null : property.GetValue(screenshot, null);
        }

        private static void Open(ListBoxItem item)
        {
            if (viewer != null)
            {
                return;
            }

            try
            {
                var list = (ListBox)ItemsControl.ItemsControlFromItemContainer(item);
                var screenshots = list.Items.Cast<object>().ToList();
                var index = list.ItemContainerGenerator.IndexFromContainer(item);
                if (index < 0)
                {
                    index = Math.Max(0, screenshots.IndexOf(item.DataContext));
                }

                var owner = Window.GetWindow(item);
                viewer = new ViewerWindow(screenshots.Select(GetImagePath).ToList(), index, owner);
                viewer.Closed += (s, e) =>
                {
                    var closed = (ViewerWindow)s;
                    viewer = null;
                    // Leave the strip on the screenshot that was shown last.
                    list.Dispatcher.BeginInvoke(new Action(() => FocusItem(list, closed.Index)), DispatcherPriority.Input);
                };
                viewer.Show();
            }
            catch (Exception e)
            {
                viewer = null;
                logger.Error(e, "Failed to open the screenshot viewer.");
            }
        }

        private static void FocusItem(ListBox list, int index)
        {
            if (index < 0 || index >= list.Items.Count)
            {
                return;
            }

            list.SelectedIndex = index;
            list.ScrollIntoView(list.Items[index]);
            list.UpdateLayout();
            var container = list.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem;
            if (container != null)
            {
                container.Focus();
            }
        }

        private class ViewerWindow : Window
        {
            private readonly List<object> paths;
            private readonly Dictionary<int, Task<ImageSource>> cache = new Dictionary<int, Task<ImageSource>>();
            private readonly Window owner;
            private readonly Image image;
            private readonly TextBlock counter;
            private readonly TextBlock message;
            private readonly Border infoPanel;
            private readonly DispatcherTimer hideInfoTimer;
            private readonly List<HwndSource> hooked = new List<HwndSource>();
            private readonly HwndSourceHook hook;

            public int Index { get; private set; }

            public int Count
            {
                get { return paths.Count; }
            }

            public ViewerWindow(List<object> paths, int index, Window owner)
            {
                this.paths = paths;
                this.owner = owner;
                Index = index;
                hook = SwallowFakeKeys;

                Title = "Screenshots";
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                ShowInTaskbar = false;
                AllowsTransparency = false;
                Background = Brushes.Black;
                Cursor = Cursors.None;
                if (owner != null)
                {
                    Owner = owner;
                    WindowStartupLocation = WindowStartupLocation.Manual;
                    // Start on the owner's monitor; maximizing then fills that monitor.
                    Left = owner.Left + 10;
                    Top = owner.Top + 10;
                    Width = 200;
                    Height = 200;
                }

                image = new Image
                {
                    Stretch = Stretch.Uniform,
                    StretchDirection = StretchDirection.Both,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

                message = new TextBlock
                {
                    Foreground = Brushes.White,
                    FontSize = 24,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Visibility = Visibility.Collapsed
                };

                counter = new TextBlock { Foreground = Brushes.White, FontSize = 22, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                var hint = new TextBlock
                {
                    Foreground = new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF)),
                    FontSize = 18,
                    Margin = new Thickness(28, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Text = "◀ ▶  Switch      A / B  Close"
                };
                var infoContent = new StackPanel { Orientation = Orientation.Horizontal };
                infoContent.Children.Add(counter);
                infoContent.Children.Add(hint);
                infoPanel = new Border
                {
                    Child = infoContent,
                    Background = new SolidColorBrush(Color.FromArgb(0xA0, 0, 0, 0)),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(22, 10, 22, 10),
                    Margin = new Thickness(0, 0, 0, 36),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    IsHitTestVisible = false
                };

                var root = new Grid { Background = Brushes.Black, Focusable = true, FocusVisualStyle = null };
                root.Children.Add(image);
                root.Children.Add(message);
                root.Children.Add(infoPanel);
                Content = root;

                hideInfoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                hideInfoTimer.Tick += (s, e) =>
                {
                    hideInfoTimer.Stop();
                    infoPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(400)));
                };

                SourceInitialized += (s, e) =>
                {
                    WindowState = WindowState.Maximized;
                    Hook(PresentationSource.FromVisual(this) as HwndSource);
                    if (owner != null)
                    {
                        Hook(PresentationSource.FromVisual(owner) as HwndSource);
                    }
                };
                Loaded += (s, e) =>
                {
                    Activate();
                    root.Focus();
                    Keyboard.Focus(root);
                    ShowAt(Index);
                };
                Closed += (s, e) =>
                {
                    hideInfoTimer.Stop();
                    foreach (var source in hooked)
                    {
                        if (!source.IsDisposed)
                        {
                            source.RemoveHook(hook);
                        }
                    }
                };
            }

            private void Hook(HwndSource source)
            {
                if (source != null && !hooked.Contains(source))
                {
                    source.AddHook(hook);
                    hooked.Add(source);
                }
            }

            // Fullscreen also sends fake arrow keys (WM_KEYDOWN with lParam 0) for controller directions;
            // the controller event already switched the screenshot, so drop them.
            private IntPtr SwallowFakeKeys(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
            {
                if ((msg == WM_KEYDOWN || msg == WM_KEYUP) && lParam == IntPtr.Zero)
                {
                    handled = true;
                }

                return IntPtr.Zero;
            }

            public void HandleButton(ControllerInput button)
            {
                if (button == GameControllerGesture.ConfirmationBinding || button == GameControllerGesture.CancellationBinding)
                {
                    Close();
                    return;
                }

                switch (button)
                {
                    case ControllerInput.DPadLeft:
                    case ControllerInput.LeftStickLeft:
                    case ControllerInput.LeftShoulder:
                    case ControllerInput.TriggerLeft:
                        Step(-1);
                        break;
                    case ControllerInput.DPadRight:
                    case ControllerInput.LeftStickRight:
                    case ControllerInput.RightShoulder:
                    case ControllerInput.TriggerRight:
                        Step(1);
                        break;
                    case ControllerInput.Back:
                    case ControllerInput.Guide:
                        Close();
                        break;
                    default:
                        ShowInfo();
                        break;
                }
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                switch (e.Key)
                {
                    case Key.Left:
                    case Key.PageUp:
                    case Key.Up:
                        Step(-1);
                        e.Handled = true;
                        break;
                    case Key.Right:
                    case Key.PageDown:
                    case Key.Down:
                    case Key.Space:
                        Step(1);
                        e.Handled = true;
                        break;
                    case Key.Home:
                        ShowAt(0);
                        e.Handled = true;
                        break;
                    case Key.End:
                        ShowAt(paths.Count - 1);
                        e.Handled = true;
                        break;
                    case Key.Escape:
                    case Key.Enter:
                    case Key.Back:
                        Close();
                        e.Handled = true;
                        break;
                }

                base.OnKeyDown(e);
            }

            protected override void OnMouseWheel(MouseWheelEventArgs e)
            {
                Step(e.Delta > 0 ? -1 : 1);
                e.Handled = true;
                base.OnMouseWheel(e);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                Cursor = null;
                base.OnMouseMove(e);
            }

            protected override void OnMouseUp(MouseButtonEventArgs e)
            {
                if (e.ChangedButton == MouseButton.Left)
                {
                    // Click the left or right edge to switch, anywhere else to close.
                    var x = e.GetPosition(this).X;
                    if (x < ActualWidth * 0.2)
                    {
                        Step(-1);
                    }
                    else if (x > ActualWidth * 0.8)
                    {
                        Step(1);
                    }
                    else
                    {
                        Close();
                    }

                    e.Handled = true;
                }
                else if (e.ChangedButton == MouseButton.Right)
                {
                    Close();
                    e.Handled = true;
                }

                base.OnMouseUp(e);
            }

            private void Step(int delta)
            {
                if (paths.Count == 0)
                {
                    return;
                }

                // Wraps around at both ends.
                ShowAt(((Index + delta) % paths.Count + paths.Count) % paths.Count);
            }

            private void ShowAt(int index)
            {
                if (index < 0 || index >= paths.Count)
                {
                    return;
                }

                Index = index;
                counter.Text = (index + 1) + " / " + paths.Count;
                ShowInfo();

                var task = Load(index);
                if (task.IsCompleted)
                {
                    Display(task);
                }
                else
                {
                    task.ContinueWith(t =>
                    {
                        if (Index == index)
                        {
                            Display(t);
                        }
                    }, TaskScheduler.FromCurrentSynchronizationContext());
                }

                // Get the neighbours ready and drop the rest.
                Load((index + 1) % paths.Count);
                Load((index - 1 + paths.Count) % paths.Count);
                foreach (var key in cache.Keys.ToList())
                {
                    int distance = Math.Abs(key - index);
                    distance = Math.Min(distance, paths.Count - distance);
                    if (distance > 2)
                    {
                        cache.Remove(key);
                    }
                }
            }

            private void Display(Task<ImageSource> task)
            {
                if (task.Status == TaskStatus.RanToCompletion && task.Result != null)
                {
                    image.Source = task.Result;
                    message.Visibility = Visibility.Collapsed;
                }
                else
                {
                    image.Source = null;
                    message.Text = "Couldn't load this screenshot.";
                    message.Visibility = Visibility.Visible;
                    if (task.Exception != null)
                    {
                        logger.Warn(task.Exception.GetBaseException(), "Failed to load screenshot " + paths[Index]);
                    }
                }
            }

            private Task<ImageSource> Load(int index)
            {
                Task<ImageSource> task;
                if (cache.TryGetValue(index, out task))
                {
                    return task;
                }

                var source = paths[index];
                if (source is ImageSource)
                {
                    var done = new TaskCompletionSource<ImageSource>();
                    done.SetResult((ImageSource)source);
                    task = done.Task;
                }
                else
                {
                    Uri uri = ToUri(source);
                    if (uri == null)
                    {
                        var failed = new TaskCompletionSource<ImageSource>();
                        failed.SetException(new FileNotFoundException("No image path."));
                        task = failed.Task;
                    }
                    else if (uri.IsFile)
                    {
                        // Decode local files off the UI thread so switching stays smooth.
                        task = Task.Factory.StartNew(() => DecodeFile(uri.LocalPath));
                    }
                    else
                    {
                        task = Download(uri);
                    }
                }

                cache[index] = task;
                return task;
            }

            private static Uri ToUri(object source)
            {
                if (source is Uri)
                {
                    return (Uri)source;
                }

                var text = source == null ? null : source.ToString();
                if (string.IsNullOrEmpty(text))
                {
                    return null;
                }

                Uri uri;
                if (Uri.TryCreate(text, UriKind.Absolute, out uri))
                {
                    return uri;
                }

                return File.Exists(text) ? new Uri(Path.GetFullPath(text)) : null;
            }

            private static ImageSource DecodeFile(string path)
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                    bitmap.StreamSource = stream;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    return bitmap;
                }
            }

            private static Task<ImageSource> Download(Uri uri)
            {
                var result = new TaskCompletionSource<ImageSource>();
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.UriSource = uri;
                bitmap.EndInit();
                if (!bitmap.IsDownloading)
                {
                    result.SetResult(bitmap);
                    return result.Task;
                }

                bitmap.DownloadCompleted += (s, e) => result.TrySetResult(bitmap);
                bitmap.DownloadFailed += (s, e) => result.TrySetException(e.ErrorException ?? new IOException("Download failed."));
                bitmap.DecodeFailed += (s, e) => result.TrySetException(e.ErrorException ?? new IOException("Decode failed."));
                return result.Task;
            }

            private void ShowInfo()
            {
                infoPanel.BeginAnimation(OpacityProperty, null);
                infoPanel.Opacity = 1;
                hideInfoTimer.Stop();
                hideInfoTimer.Start();
            }
        }
    }
}
