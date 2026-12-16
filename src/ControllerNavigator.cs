using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Playnite;
using Playnite.Input;
using Playnite.SDK;
using Playnite.SDK.Events;

namespace FullscreenEditMetadata
{
    /// <summary>
    /// Gamepad support for the desktop windows opened from fullscreen (the game editor and the dialogs it opens).
    /// Fullscreen Playnite raises every controller button as a GameControllerInputEventArgs (a key event with
    /// Key.None, which desktop controls ignore) and also sends fake arrow-key messages for directions. This class
    /// swallows the fake arrow keys in these windows and turns the controller events into focus navigation and actions.
    /// </summary>
    public static class ControllerNavigator
    {
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;

        private static readonly ILogger logger = LogManager.GetLogger();
        private static readonly Assembly fullscreenAssembly = typeof(Playnite.FullscreenApp.FullscreenDialogs).Assembly;
        private static readonly MethodInfo buttonOnClick = typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo menuItemOnClick = typeof(MenuItem).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly HashSet<HwndSource> hookedSources = new HashSet<HwndSource>();
        private static readonly HwndSourceHook hook = WndProc;
        private static int sessions;
        private static bool handlersRegistered;
        private static FocusAdorner adorner;
        private static bool showHighlight;
        private static IDialogsFactory textDialogs;

        /// <summary>
        /// Last action taken, for diagnostics.
        /// </summary>
        public static string LastAction { get; private set; }

        public static void Begin(IDialogsFactory fullscreenDialogs)
        {
            textDialogs = fullscreenDialogs;
            sessions++;
            if (sessions > 1)
            {
                return;
            }

            if (!handlersRegistered)
            {
                EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindowLoaded), true);
                EventManager.RegisterClassHandler(typeof(UIElement), Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnGotFocus), true);
                EventManager.RegisterClassHandler(typeof(UIElement), Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(OnMouseDown), true);
                handlersRegistered = true;
            }

            InputManager.Current.PreProcessInput += OnPreProcessInput;
            // Show the highlight from the start (the editor is usually opened with the controller);
            // a mouse click hides it until the next button press.
            showHighlight = true;
            foreach (Window window in Application.Current.Windows)
            {
                HookWindow(window);
            }
        }

        public static void End()
        {
            sessions--;
            if (sessions > 0)
            {
                return;
            }

            sessions = 0;
            InputManager.Current.PreProcessInput -= OnPreProcessInput;
            foreach (var source in hookedSources.ToList())
            {
                try
                {
                    if (!source.IsDisposed)
                    {
                        source.RemoveHook(hook);
                    }
                }
                catch
                {
                }
            }

            hookedSources.Clear();
            RemoveHighlight();
        }

        public static bool Active
        {
            get { return sessions > 0; }
        }

        private static void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            if (!Active || !ReferenceEquals(sender, e.OriginalSource))
            {
                return;
            }

            var window = (Window)sender;
            HookWindow(window);
            if (IsOurWindow(window) && showHighlight)
            {
                // Opened by a controller action: put the highlight on something in the new window.
                window.Dispatcher.BeginInvoke(new Action(() => EnsureFocusIn(window)), DispatcherPriority.Input);
            }
        }

        private static void HookWindow(Window window)
        {
            var source = PresentationSource.FromVisual(window) as HwndSource;
            if (source == null || hookedSources.Contains(source))
            {
                return;
            }

            source.AddHook(hook);
            hookedSources.Add(source);
        }

        // Fullscreen sends direction keys with SendMessage(WM_KEYDOWN, vk, 0). A real key press always has a
        // repeat count in lParam, so lParam 0 identifies the fake ones.
        private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_KEYDOWN && msg != WM_KEYUP && msg != WM_SYSKEYDOWN && msg != WM_SYSKEYUP)
            {
                return IntPtr.Zero;
            }

            if (lParam != IntPtr.Zero || !Active)
            {
                return IntPtr.Zero;
            }

            var focused = Keyboard.FocusedElement as DependencyObject;
            if (focused == null ? IsOurWindow(GetActiveWindow()) : IsOurs(focused))
            {
                handled = true;
            }

            return IntPtr.Zero;
        }

        private static void OnPreProcessInput(object sender, PreProcessInputEventArgs e)
        {
            var input = e.StagingItem.Input as GameControllerInputEventArgs;
            if (input == null)
            {
                return;
            }

            var focused = Keyboard.FocusedElement as DependencyObject;
            var window = GetActiveWindow();
            bool ours = focused != null && !(focused is Window) ? IsOurs(focused) : IsOurWindow(window);
            if (!ours)
            {
                return;
            }

            e.Cancel();
            if (input.ButtonState != ControllerInputState.Pressed)
            {
                return;
            }

            // Act after input processing: some actions open dialogs, which shouldn't run inside the input pipeline.
            var button = input.Button;
            Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    HandleButton(button, GetActiveWindow());
                    // Real input makes buttons re-check whether they're enabled; these actions come from code.
                    CommandManager.InvalidateRequerySuggested();
                }
                catch (Exception ex)
                {
                    logger.Error(ex, "Failed to handle controller input " + button);
                }
            }), DispatcherPriority.Input);
        }

        public static void HandleButton(ControllerInput button, Window activeWindow)
        {
            showHighlight = true;
            var focused = Keyboard.FocusedElement as FrameworkElement;
            if (focused == null || focused is Window || !IsOurs(focused))
            {
                if (activeWindow != null && IsOurWindow(activeWindow))
                {
                    EnsureFocusIn(activeWindow);
                    LastAction = "focus first in " + activeWindow.GetType().Name;
                }

                return;
            }

            UpdateHighlight(focused);
            if (button == GameControllerGesture.ConfirmationBinding)
            {
                Activate(focused);
                return;
            }

            if (button == GameControllerGesture.CancellationBinding)
            {
                Back(focused);
                return;
            }

            switch (button)
            {
                case ControllerInput.DPadUp:
                case ControllerInput.LeftStickUp:
                    Move(focused, FocusNavigationDirection.Up);
                    break;
                case ControllerInput.DPadDown:
                case ControllerInput.LeftStickDown:
                    Move(focused, FocusNavigationDirection.Down);
                    break;
                case ControllerInput.DPadLeft:
                case ControllerInput.LeftStickLeft:
                    Move(focused, FocusNavigationDirection.Left);
                    break;
                case ControllerInput.DPadRight:
                case ControllerInput.LeftStickRight:
                    Move(focused, FocusNavigationDirection.Right);
                    break;
                case ControllerInput.LeftShoulder:
                    SwitchTab(focused, -1);
                    break;
                case ControllerInput.RightShoulder:
                    SwitchTab(focused, 1);
                    break;
                case ControllerInput.TriggerLeft:
                    Scroll(focused, -1, true);
                    break;
                case ControllerInput.TriggerRight:
                    Scroll(focused, 1, true);
                    break;
                case ControllerInput.RightStickUp:
                    Scroll(focused, -1, false);
                    break;
                case ControllerInput.RightStickDown:
                    Scroll(focused, 1, false);
                    break;
                case ControllerInput.X:
                    ClickNamedButton(focused, "ButtonDownload");
                    break;
                case ControllerInput.Y:
                    EditSearch(focused);
                    break;
                case ControllerInput.Start:
                    ConfirmWindow(focused);
                    break;
                case ControllerInput.Back:
                    CloseOpenPopup(focused);
                    SendKey(Key.Escape);
                    LastAction = "escape";
                    break;
            }
        }

        #region Ownership

        private static Window GetActiveWindow()
        {
            foreach (Window window in Application.Current.Windows)
            {
                if (window.IsActive)
                {
                    return window;
                }
            }

            return null;
        }

        private static bool IsOurWindow(Window window)
        {
            return window != null && window.GetType().Assembly != fullscreenAssembly;
        }

        /// <summary>
        /// Whether the element is in one of the desktop windows, or in a popup or menu that belongs to one.
        /// </summary>
        public static bool IsOurs(DependencyObject element)
        {
            for (int depth = 0; element != null && depth < 10; depth++)
            {
                var window = element as Window ?? Window.GetWindow(element);
                if (window != null)
                {
                    return IsOurWindow(window);
                }

                element = GetPopupOwner(element);
            }

            return false;
        }

        private static DependencyObject GetVisualRoot(DependencyObject element)
        {
            DependencyObject current = element;
            while (true)
            {
                DependencyObject parent = current is Visual || current is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(current) : null;
                if (parent == null)
                {
                    parent = LogicalTreeHelper.GetParent(current);
                    if (parent == null || parent is Popup)
                    {
                        return current;
                    }
                }

                current = parent;
            }
        }

        /// <summary>
        /// The element a popup or context menu containing this element belongs to.
        /// </summary>
        private static DependencyObject GetPopupOwner(DependencyObject element)
        {
            var popup = FindPopup(element);
            if (popup != null)
            {
                if (popup.PlacementTarget != null)
                {
                    return popup.PlacementTarget;
                }

                if (popup.TemplatedParent != null)
                {
                    return popup.TemplatedParent;
                }

                return LogicalTreeHelper.GetParent(popup) ?? VisualTreeHelper.GetParent(popup);
            }

            var menu = FindAncestor<ContextMenu>(element);
            if (menu != null)
            {
                return menu.PlacementTarget;
            }

            return null;
        }

        private static Popup FindPopup(DependencyObject element)
        {
            DependencyObject current = element;
            while (current != null)
            {
                var logical = LogicalTreeHelper.GetParent(current) as Popup;
                if (logical != null)
                {
                    return logical;
                }

                var visual = current is Visual ? VisualTreeHelper.GetParent(current) : null;
                if (visual == null)
                {
                    // Popup root: its Parent is the Popup.
                    var fe = current as FrameworkElement;
                    if (fe != null && fe.Parent is Popup)
                    {
                        return (Popup)fe.Parent;
                    }

                    return null;
                }

                current = visual;
            }

            return null;
        }

        private static T FindAncestor<T>(DependencyObject element) where T : DependencyObject
        {
            var current = element;
            while (current != null)
            {
                var match = current as T;
                if (match != null)
                {
                    return match;
                }

                current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
            }

            return null;
        }

        #endregion

        #region Focus

        private static bool IsFocusTarget(UIElement element)
        {
            if (!element.Focusable || !element.IsVisible || !element.IsEnabled)
            {
                return false;
            }

            var control = element as Control;
            if (control != null && !control.IsTabStop)
            {
                return false;
            }

            return IsInteractive(element);
        }

        /// <summary>
        /// Plain containers are focusable in WPF but do nothing when focused: the highlight should skip them.
        /// </summary>
        private static bool IsInteractive(UIElement element)
        {
            var type = element.GetType();
            if (element is Window || element is ScrollViewer || element is Label || element is ToolTip || element is GroupBox)
            {
                return false;
            }

            return type != typeof(ContentControl) && type != typeof(UserControl) && type != typeof(ItemsControl)
                && type != typeof(HeaderedContentControl) && type != typeof(Control) && type != typeof(Frame);
        }

        /// <summary>
        /// The first usable element in document order (top of the layout first, as a reader would go).
        /// </summary>
        private static UIElement FindFirstFocusable(DependencyObject root)
        {
            return FindDescendants<UIElement>(root).FirstOrDefault(IsFocusTarget);
        }

        private static void EnsureFocusIn(Window window)
        {
            var focused = Keyboard.FocusedElement as DependencyObject;
            if (focused != null && !(focused is Window) && IsOurs(focused))
            {
                UpdateHighlight(focused as FrameworkElement);
                return;
            }

            // Start where the keyboard's Tab key would: the window's first tab stop that can be used.
            try
            {
                window.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                for (int i = 0; i < 12; i++)
                {
                    var current = Keyboard.FocusedElement as UIElement;
                    if (current == null || current is Window || (IsFocusTarget(current) && IsOurs(current)))
                    {
                        break;
                    }

                    if (!current.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)))
                    {
                        break;
                    }
                }
            }
            catch (Exception e)
            {
                logger.Warn(e, "Failed to move focus to the first element.");
            }

            var now = Keyboard.FocusedElement as UIElement;
            if (now != null && !(now is Window) && IsFocusTarget(now) && IsOurs(now))
            {
                FocusElement(now);
                return;
            }

            var first = FindFirstFocusable(window);
            if (first != null)
            {
                FocusElement(first);
            }
        }

        private static void FocusElement(UIElement element)
        {
            element.Focus();
            Keyboard.Focus(element);
            var fe = element as FrameworkElement;
            if (fe != null)
            {
                fe.BringIntoView();
            }

            UpdateHighlight(fe);
        }

        private static void Move(FrameworkElement focused, FocusNavigationDirection direction)
        {
            var before = Keyboard.FocusedElement;
            bool moved = false;

            // In a list stacked in the direction of travel, go item by item (WPF's spatial search is unreliable
            // in long virtualized lists); past either end, leave the list.
            ItemsControl fromList = null;
            DependencyObject from = focused;
            var item = focused as ListBoxItem;
            if (item != null)
            {
                fromList = ItemsControl.ItemsControlFromItemContainer(item);
                if (fromList != null && IsAlong(GetStackOrientation(item), direction))
                {
                    int index = fromList.ItemContainerGenerator.IndexFromContainer(item);
                    int target = index + (direction == FocusNavigationDirection.Up || direction == FocusNavigationDirection.Left ? -1 : 1);
                    if (index >= 0 && target >= 0 && target < fromList.Items.Count)
                    {
                        FocusItemAt(fromList, target);
                        LastAction = "move " + direction + " in list";
                        return;
                    }

                    from = fromList;
                }
            }

            // Look further in the same direction past elements that can't be used.
            for (int i = 0; i < 12 && !moved; i++)
            {
                var candidate = from is UIElement ? ((UIElement)from).PredictFocus(direction) : null;
                var next = candidate as UIElement;
                if (next == null || ReferenceEquals(next, from) || !IsInDirection(focused, next, direction))
                {
                    // WPF sometimes wraps around or picks something behind: leave it to the position search below.
                    break;
                }

                var nextItem = next as ListBoxItem;
                var nextList = nextItem != null ? ItemsControl.ItemsControlFromItemContainer(nextItem) : null;
                if (nextList != null && ReferenceEquals(nextList, fromList))
                {
                    // Still inside the list being left.
                    from = next;
                    continue;
                }

                if (nextList != null && GetStackOrientation(nextItem) != null && IsOurs(next))
                {
                    // Entering a list: start at its selected item, or its first one.
                    var selector = nextList as Selector;
                    int start = selector != null && selector.SelectedIndex >= 0 ? selector.SelectedIndex : 0;
                    FocusItemAt(nextList, start);
                    moved = !ReferenceEquals(before, Keyboard.FocusedElement);
                    break;
                }

                if (IsFocusTarget(next) && IsOurs(next))
                {
                    FocusElement(next);
                    moved = !ReferenceEquals(before, Keyboard.FocusedElement);
                    break;
                }

                from = next;
            }

            if (!moved)
            {
                // WPF found nothing (it often can't in grids and wrap panels): search by position ourselves.
                // Inside a list, look at the list's items first.
                UIElement target = null;
                if (item != null && fromList != null)
                {
                    var host = GetItemsHost(item);
                    if (host != null)
                    {
                        target = FindNearest(item, direction, host.Children.OfType<UIElement>().Where(a => IsFocusTarget(a)));
                    }
                }

                if (target == null)
                {
                    var root = GetVisualRoot(focused);
                    target = FindNearest(focused, direction, FindDescendants<UIElement>(root).Where(a => IsFocusTarget(a) && !(a is ListBoxItem && fromList != null && ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(a), fromList))));
                }

                if (target != null && IsOurs(target))
                {
                    var targetItem = target as ListBoxItem;
                    var targetList = targetItem != null ? ItemsControl.ItemsControlFromItemContainer(targetItem) : null;
                    if (targetList != null && !ReferenceEquals(targetList, fromList) && GetStackOrientation(targetItem) != null)
                    {
                        var selector = targetList as Selector;
                        FocusItemAt(targetList, selector != null && selector.SelectedIndex >= 0 ? selector.SelectedIndex : 0);
                    }
                    else
                    {
                        FocusElement(target);
                    }

                    moved = !ReferenceEquals(before, Keyboard.FocusedElement);
                }
            }

            // Nothing in that direction: stay put (at a window or list edge).
            var now = Keyboard.FocusedElement as FrameworkElement;
            if (now != null && !IsOurs(now) && focused.IsVisible)
            {
                // Never leave the editor for the fullscreen window behind it.
                FocusElement(focused);
            }

            if (now != null)
            {
                now.BringIntoView();
                UpdateHighlight(now);
            }

            LastAction = "move " + direction + (moved ? "" : " (no target)");
        }

        /// <summary>
        /// The candidate nearest to the element in the given direction, preferring ones in line with it.
        /// </summary>
        private static UIElement FindNearest(UIElement from, FocusNavigationDirection direction, IEnumerable<UIElement> candidates)
        {
            var root = GetVisualRoot(from) as Visual;
            if (root == null)
            {
                return null;
            }

            Rect origin;
            try
            {
                origin = from.TransformToAncestor(root).TransformBounds(new Rect(from.RenderSize));
            }
            catch (InvalidOperationException)
            {
                return null;
            }

            UIElement best = null;
            double bestScore = double.MaxValue;
            foreach (var candidate in candidates)
            {
                if (ReferenceEquals(candidate, from) || candidate.RenderSize.Width < 1 || candidate.RenderSize.Height < 1)
                {
                    continue;
                }

                Rect rect;
                try
                {
                    if (!ReferenceEquals(GetVisualRoot(candidate), root))
                    {
                        continue;
                    }

                    rect = candidate.TransformToAncestor(root).TransformBounds(new Rect(candidate.RenderSize));
                }
                catch (InvalidOperationException)
                {
                    continue;
                }

                // Skip the element's own parts and containers.
                if (rect.Contains(origin) || origin.Contains(rect))
                {
                    continue;
                }

                double along, across;
                switch (direction)
                {
                    case FocusNavigationDirection.Right:
                        along = rect.Left - origin.Right;
                        across = Gap(rect.Top, rect.Bottom, origin.Top, origin.Bottom);
                        break;
                    case FocusNavigationDirection.Left:
                        along = origin.Left - rect.Right;
                        across = Gap(rect.Top, rect.Bottom, origin.Top, origin.Bottom);
                        break;
                    case FocusNavigationDirection.Down:
                        along = rect.Top - origin.Bottom;
                        across = Gap(rect.Left, rect.Right, origin.Left, origin.Right);
                        break;
                    default:
                        along = origin.Top - rect.Bottom;
                        across = Gap(rect.Left, rect.Right, origin.Left, origin.Right);
                        break;
                }

                // Must lie beyond the element's edge (a few pixels of overlap allowed).
                if (along < -4)
                {
                    continue;
                }

                double score = Math.Max(along, 0) + across * 3;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = candidate;
                }
            }

            return best;
        }

        /// <summary>
        /// Whether the target lies in the given direction from the element (by their centers; different trees count as yes).
        /// </summary>
        private static bool IsInDirection(UIElement from, UIElement to, FocusNavigationDirection direction)
        {
            var root = GetVisualRoot(from) as Visual;
            if (root == null || !ReferenceEquals(GetVisualRoot(to), root))
            {
                return true;
            }

            try
            {
                var a = from.TransformToAncestor(root).TransformBounds(new Rect(from.RenderSize));
                var b = to.TransformToAncestor(root).TransformBounds(new Rect(to.RenderSize));
                var ca = new Point(a.Left + a.Width / 2, a.Top + a.Height / 2);
                var cb = new Point(b.Left + b.Width / 2, b.Top + b.Height / 2);
                switch (direction)
                {
                    case FocusNavigationDirection.Up: return cb.Y < ca.Y - 1;
                    case FocusNavigationDirection.Down: return cb.Y > ca.Y + 1;
                    case FocusNavigationDirection.Left: return cb.X < ca.X - 1;
                    case FocusNavigationDirection.Right: return cb.X > ca.X + 1;
                }
            }
            catch (InvalidOperationException)
            {
            }

            return true;
        }

        private static double Gap(double start1, double end1, double start2, double end2)
        {
            if (end1 < start2)
            {
                return start2 - end1;
            }

            if (end2 < start1)
            {
                return start1 - end2;
            }

            return 0;
        }

        private static Panel GetItemsHost(ListBoxItem item)
        {
            DependencyObject current = VisualTreeHelper.GetParent(item);
            while (current != null)
            {
                var panel = current as Panel;
                if (panel != null && panel.IsItemsHost)
                {
                    return panel;
                }

                if (current is ItemsControl)
                {
                    return null;
                }

                current = VisualTreeHelper.GetParent(current);
            }

            return null;
        }

        private static Orientation? GetStackOrientation(ListBoxItem item)
        {
            var parent = GetItemsHost(item);
            var virtualizing = parent as VirtualizingStackPanel;
            if (virtualizing != null)
            {
                return virtualizing.Orientation;
            }

            var stack = parent as StackPanel;
            if (stack != null)
            {
                return stack.Orientation;
            }

            return null;
        }

        private static bool IsAlong(Orientation? orientation, FocusNavigationDirection direction)
        {
            if (orientation == Orientation.Vertical)
            {
                return direction == FocusNavigationDirection.Up || direction == FocusNavigationDirection.Down;
            }

            if (orientation == Orientation.Horizontal)
            {
                return direction == FocusNavigationDirection.Left || direction == FocusNavigationDirection.Right;
            }

            return false;
        }

        private static void FocusItemAt(ItemsControl list, int index)
        {
            if (index < 0 || index >= list.Items.Count)
            {
                return;
            }

            var listBox = list as ListBox;
            if (listBox != null)
            {
                listBox.ScrollIntoView(list.Items[index]);
            }

            list.UpdateLayout();
            var container = list.ItemContainerGenerator.ContainerFromIndex(index) as UIElement;
            if (container == null)
            {
                // Virtualized and not generated yet: let layout catch up.
                list.Dispatcher.BeginInvoke(new Action(() =>
                {
                    var late = list.ItemContainerGenerator.ContainerFromIndex(index) as UIElement;
                    if (late != null)
                    {
                        FocusElement(late);
                    }
                }), DispatcherPriority.Loaded);
                return;
            }

            FocusElement(container);
        }

        private static void OnGotFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (!Active || !ReferenceEquals(sender, e.NewFocus) || !showHighlight)
            {
                return;
            }

            var element = e.NewFocus as FrameworkElement;
            if (element != null && IsOurs(element) && !(element is Window))
            {
                UpdateHighlight(element);
            }
        }

        private static void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (Active && showHighlight && sender is Window)
            {
                // Back to the mouse: hide the controller highlight until the next button press.
                showHighlight = false;
                RemoveHighlight();
            }
        }

        private static void UpdateHighlight(FrameworkElement element)
        {
            if (!showHighlight || element == null || element is Window)
            {
                RemoveHighlight();
                return;
            }

            if (adorner != null && ReferenceEquals(adorner.AdornedElement, element))
            {
                adorner.InvalidateVisual();
                return;
            }

            RemoveHighlight();
            var layer = AdornerLayer.GetAdornerLayer(element);
            if (layer == null)
            {
                return;
            }

            adorner = new FocusAdorner(element);
            layer.Add(adorner);
        }

        private static void RemoveHighlight()
        {
            if (adorner == null)
            {
                return;
            }

            var layer = AdornerLayer.GetAdornerLayer(adorner.AdornedElement);
            if (layer != null)
            {
                layer.Remove(adorner);
            }

            adorner = null;
        }

        #endregion

        #region Actions

        private static void Activate(FrameworkElement focused)
        {
            var popupsBefore = GetOpenPopupRoots();
            var textBox = focused as TextBox;
            if (textBox != null)
            {
                EditText(textBox);
                return;
            }

            var comboItem = focused as ComboBoxItem;
            if (comboItem != null)
            {
                var combo = ItemsControl.ItemsControlFromItemContainer(comboItem) as ComboBox;
                if (combo != null)
                {
                    combo.SelectedItem = combo.ItemContainerGenerator.ItemFromContainer(comboItem);
                    combo.IsDropDownOpen = false;
                    FocusElement(combo);
                    LastAction = "choose combo item";
                    return;
                }
            }

            var combo2 = focused as ComboBox;
            if (combo2 != null)
            {
                combo2.IsDropDownOpen = true;
                combo2.Dispatcher.BeginInvoke(new Action(() => FocusComboItem(combo2)), DispatcherPriority.Input);
                LastAction = "open combo";
                return;
            }

            var listItem = focused as ListBoxItem;
            if (listItem != null)
            {
                ChooseListItem(listItem);
                return;
            }

            var tab = focused as TabItem;
            if (tab != null)
            {
                tab.IsSelected = true;
                LastAction = "select tab";
                return;
            }

            var menuItem = focused as MenuItem;
            if (menuItem != null)
            {
                if (menuItem.HasItems)
                {
                    menuItem.IsSubmenuOpen = true;
                    menuItem.Dispatcher.BeginInvoke(new Action(() => FocusPopupAfter(popupsBefore)), DispatcherPriority.Input);
                }
                else
                {
                    menuItemOnClick.Invoke(menuItem, null);
                }

                LastAction = "menu item";
                return;
            }

            var expander = focused as Expander;
            if (expander != null)
            {
                expander.IsExpanded = !expander.IsExpanded;
                LastAction = "toggle expander";
                return;
            }

            var button = focused as ButtonBase;
            if (button == null && !(focused is ItemsControl))
            {
                // A composite control (like the genre/developer pickers): press the button inside it that opens its list.
                button = FindDescendants<ToggleButton>(focused).FirstOrDefault(a => a.IsVisible && a.IsEnabled)
                    ?? FindDescendants<ButtonBase>(focused).FirstOrDefault(a => a.IsVisible && a.IsEnabled);
            }

            if (button != null)
            {
                if (button.IsEnabled)
                {
                    ClickButton(button, popupsBefore);
                }

                return;
            }

            LastAction = "nothing to activate on " + Describe(focused);
        }

        /// <summary>
        /// Clicks the button like a mouse would, then moves the highlight into any menu or dropdown it opened.
        /// </summary>
        private static void ClickButton(ButtonBase button, List<DependencyObject> popupsBefore)
        {
            buttonOnClick.Invoke(button, null);
            LastAction = "click " + Describe(button);
            button.Dispatcher.BeginInvoke(new Action(() =>
            {
                // Buttons like "Download Metadata..." open their menu on mouse-up, which a click doesn't raise.
                var menu = button.ContextMenu;
                if (menu != null && !menu.IsOpen && button.IsVisible)
                {
                    menu.PlacementTarget = button;
                    menu.Placement = PlacementMode.Top;
                    menu.IsOpen = true;
                    LastAction += ", open menu";
                    button.Dispatcher.BeginInvoke(new Action(() => FocusPopupAfter(popupsBefore)), DispatcherPriority.Input);
                    return;
                }

                FocusPopupAfter(popupsBefore);
            }), DispatcherPriority.Input);
        }

        private static void FocusComboItem(ComboBox combo)
        {
            if (!combo.IsDropDownOpen)
            {
                return;
            }

            combo.UpdateLayout();
            var container = combo.SelectedItem != null ? combo.ItemContainerGenerator.ContainerFromItem(combo.SelectedItem) as UIElement : null;
            if (container == null && combo.Items.Count > 0)
            {
                container = combo.ItemContainerGenerator.ContainerFromIndex(0) as UIElement;
            }

            if (container != null)
            {
                FocusElement(container);
            }
        }

        private static void ChooseListItem(ListBoxItem item)
        {
            var list = ItemsControl.ItemsControlFromItemContainer(item) as ListBox;
            if (list == null)
            {
                item.IsSelected = true;
                return;
            }

            var window = Window.GetWindow(item);
            if (list.SelectionMode == SelectionMode.Single)
            {
                list.SelectedItem = list.ItemContainerGenerator.ItemFromContainer(item);
                FocusElement(item);
                // Buttons re-check their commands only after input; selecting from code needs a nudge.
                CommandManager.InvalidateRequerySuggested();
                LastAction = "select list item";

                // In a pick-one dialog (game search, image choice), choosing an item is the whole point: confirm it.
                if (window is Playnite.DesktopApp.Windows.ItemSelectionWithSearchWindow || window is Playnite.DesktopApp.Windows.ImageSelectionWindow)
                {
                    var ok = FindConfirmButton(window);
                    if (ok != null)
                    {
                        ok.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (ok.IsEnabled && ok.IsVisible)
                            {
                                buttonOnClick.Invoke(ok, null);
                            }
                        }), DispatcherPriority.ApplicationIdle);
                        LastAction = "choose list item and confirm";
                    }
                }
            }
            else
            {
                item.IsSelected = !item.IsSelected;
                LastAction = "toggle list item";
            }
        }

        private static void EditText(TextBox textBox)
        {
            if (textBox.IsReadOnly || !textBox.IsEnabled)
            {
                LastAction = "read-only text";
                return;
            }

            var label = GetFieldLabel(textBox);
            StringSelectionDialogResult result;
            try
            {
                result = textDialogs.SelectString(label, label, textBox.Text ?? string.Empty);
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to open text input.");
                return;
            }

            if (result != null && result.Result)
            {
                textBox.Text = result.SelectedString ?? string.Empty;
                textBox.CaretIndex = textBox.Text.Length;
                var binding = BindingOperations.GetBindingExpression(textBox, TextBox.TextProperty);
                if (binding != null)
                {
                    binding.UpdateSource();
                }
            }

            FocusElement(textBox);
            LastAction = "edit text " + label + (result != null && result.Result ? " (changed)" : " (cancelled)");
        }

        /// <summary>
        /// A readable name for a text field, from the property it is bound to ("EditingGame.ReleaseDate" gives "Release Date").
        /// </summary>
        private static string GetFieldLabel(TextBox textBox)
        {
            var name = System.Windows.Automation.AutomationProperties.GetName(textBox);
            if (!string.IsNullOrEmpty(name))
            {
                return name;
            }

            var binding = BindingOperations.GetBinding(textBox, TextBox.TextProperty);
            if (binding != null && binding.Path != null && !string.IsNullOrEmpty(binding.Path.Path))
            {
                var path = binding.Path.Path;
                var last = path.Split('.').Last().Trim('[', ']');
                var sb = new StringBuilder();
                foreach (var c in last)
                {
                    if (char.IsUpper(c) && sb.Length > 0)
                    {
                        sb.Append(' ');
                    }

                    sb.Append(c);
                }

                if (sb.Length > 0)
                {
                    return sb.ToString();
                }
            }

            return ResourceProvider.GetString("LOCSearchLabel") ?? "Text";
        }

        private static void Back(FrameworkElement focused)
        {
            if (CloseOpenPopup(focused))
            {
                return;
            }

            SendKey(Key.Escape);
            LastAction = "escape";
        }

        /// <summary>
        /// Closes the dropdown, picker or menu that contains the element and puts focus back on its owner.
        /// </summary>
        private static bool CloseOpenPopup(FrameworkElement focused)
        {
            var menu = FindAncestor<ContextMenu>(focused);
            if (menu != null && menu.IsOpen)
            {
                var target = menu.PlacementTarget as UIElement;
                menu.IsOpen = false;
                if (target != null)
                {
                    FocusElement(target);
                }

                LastAction = "close menu";
                return true;
            }

            var popup = FindPopup(focused);
            if (popup == null || !popup.IsOpen)
            {
                return false;
            }

            var owner = (popup.TemplatedParent ?? popup.PlacementTarget) as UIElement;
            var combo = popup.TemplatedParent as ComboBox;
            if (combo != null)
            {
                combo.IsDropDownOpen = false;
            }
            else
            {
                popup.SetCurrentValue(Popup.IsOpenProperty, false);
            }

            if (owner != null)
            {
                var target = owner.Focusable ? owner : FindFirstFocusable(owner);
                if (target != null)
                {
                    FocusElement(target);
                }
            }

            LastAction = "close popup";
            return true;
        }

        private static List<DependencyObject> GetOpenPopupRoots()
        {
            var roots = new List<DependencyObject>();
            foreach (PresentationSource source in PresentationSource.CurrentSources)
            {
                var root = source.RootVisual;
                if (root != null && root.GetType().Name == "PopupRoot" && ((UIElement)root).IsVisible)
                {
                    roots.Add(root);
                }
            }

            return roots;
        }

        private static void FocusPopupAfter(List<DependencyObject> before)
        {
            foreach (var root in GetOpenPopupRoots())
            {
                if (before.Contains(root))
                {
                    continue;
                }

                if (!IsOurs(FirstChild(root) ?? root))
                {
                    continue;
                }

                // Start on the list in the popup (menu entries, picker checkboxes) rather than on its search box.
                var first = FindDescendants<UIElement>(root).FirstOrDefault(a =>
                        (a is MenuItem || a is CheckBox || a is ListBoxItem) && IsFocusTarget(a))
                    ?? FindFirstFocusable(root);
                if (first != null)
                {
                    FocusElement(first);
                    LastAction += ", focus popup";
                }

                return;
            }
        }

        private static DependencyObject FirstChild(DependencyObject root)
        {
            DependencyObject current = root;
            for (int i = 0; i < 6 && current != null; i++)
            {
                if (VisualTreeHelper.GetChildrenCount(current) == 0)
                {
                    break;
                }

                current = VisualTreeHelper.GetChild(current, 0);
                if (current is ContextMenu || LogicalTreeHelper.GetParent(current) is Popup)
                {
                    return current;
                }
            }

            return current;
        }

        private static void SwitchTab(FrameworkElement focused, int step)
        {
            var window = Window.GetWindow(focused);
            var tabs = FindAncestor<TabControl>(focused) ?? (window != null ? FindDescendants<TabControl>(window).FirstOrDefault(a => a.IsVisible) : null);
            if (tabs == null || tabs.Items.Count == 0)
            {
                LastAction = "no tabs";
                return;
            }

            CloseOpenPopup(focused);
            int count = tabs.Items.Count;
            int index = tabs.SelectedIndex;
            for (int i = 0; i < count; i++)
            {
                index = (index + step + count) % count;
                var item = tabs.ItemContainerGenerator.ContainerFromIndex(index) as TabItem;
                if (item == null || (item.IsEnabled && item.Visibility == Visibility.Visible))
                {
                    break;
                }
            }

            tabs.SelectedIndex = index;
            tabs.UpdateLayout();
            var content = FindDescendants<ContentPresenter>(tabs).FirstOrDefault(a => a.Name == "PART_SelectedContentHost");
            var first = FindFirstFocusable((DependencyObject)content ?? tabs);
            var header = tabs.ItemContainerGenerator.ContainerFromIndex(index) as UIElement;
            FocusElement(first ?? header ?? tabs);
            LastAction = "tab " + index;
        }

        private static void Scroll(FrameworkElement focused, int direction, bool page)
        {
            var viewer = FindAncestor<ScrollViewer>(focused);
            if (viewer == null)
            {
                var window = Window.GetWindow(focused);
                if (window != null)
                {
                    viewer = FindDescendants<ScrollViewer>(window).FirstOrDefault(a => a.IsVisible && a.ScrollableHeight > 0);
                }
            }

            if (viewer == null)
            {
                LastAction = "nothing to scroll";
                return;
            }

            if (page)
            {
                if (direction < 0) viewer.PageUp(); else viewer.PageDown();
            }
            else
            {
                if (direction < 0) viewer.LineUp(); else viewer.LineDown();
            }

            LastAction = "scroll";
        }

        private static void ClickNamedButton(FrameworkElement focused, string name)
        {
            var window = Window.GetWindow(focused);
            if (window == null)
            {
                return;
            }

            var button = window.FindName(name) as ButtonBase;
            if (button == null || !button.IsVisible || !button.IsEnabled)
            {
                LastAction = "no " + name;
                return;
            }

            CloseOpenPopup(focused);
            var before = GetOpenPopupRoots();
            FocusElement(button);
            ClickButton(button, before);
        }

        private static void EditSearch(FrameworkElement focused)
        {
            var window = Window.GetWindow(focused);
            if (window == null)
            {
                return;
            }

            var search = window.FindName("TextSearch") as TextBox;
            if (search == null || !search.IsVisible)
            {
                LastAction = "no search box";
                return;
            }

            var before = search.Text;
            FocusElement(search);
            EditText(search);
            var searchButton = window.FindName("ButtonSearch") as ButtonBase;
            if (search.Text != before && searchButton != null && searchButton.IsEnabled)
            {
                buttonOnClick.Invoke(searchButton, null);
                LastAction += ", search";
            }
        }

        private static void ConfirmWindow(FrameworkElement focused)
        {
            var window = Window.GetWindow(focused);
            var button = window != null ? FindConfirmButton(window) : null;
            if (button == null)
            {
                LastAction = "no confirm button";
                return;
            }

            CloseOpenPopup(focused);

            // On an item of a pick-one list, Start means "this one": select it before confirming.
            var item = focused as ListBoxItem;
            var list = item != null ? ItemsControl.ItemsControlFromItemContainer(item) as ListBox : null;
            if (list != null && list.SelectionMode == SelectionMode.Single && !item.IsSelected)
            {
                list.SelectedItem = list.ItemContainerGenerator.ItemFromContainer(item);
                CommandManager.InvalidateRequerySuggested();
            }

            button.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (button.IsEnabled && button.IsVisible)
                {
                    buttonOnClick.Invoke(button, null);
                }
            }), DispatcherPriority.ApplicationIdle);
            LastAction = "confirm " + Describe(button);
        }

        /// <summary>
        /// The window's default button, or Playnite's usual OK/Save button (named ButtonOK in its dialogs).
        /// </summary>
        private static ButtonBase FindConfirmButton(Window window)
        {
            var button = FindDescendants<Button>(window).FirstOrDefault(a => a.IsDefault && a.IsVisible);
            if (button != null)
            {
                return button;
            }

            var named = window.FindName("ButtonOK") as ButtonBase;
            return named != null && named.IsVisible ? named : null;
        }

        private static void SendKey(Key key)
        {
            var target = Keyboard.FocusedElement;
            var source = Keyboard.PrimaryDevice.ActiveSource;
            if (target == null || source == null)
            {
                return;
            }

            var down = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            InputManager.Current.ProcessInput(down);
            if (!down.Handled)
            {
                var main = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.KeyDownEvent };
                InputManager.Current.ProcessInput(main);
            }
        }

        #endregion

        #region Helpers

        public static IEnumerable<T> FindDescendants<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null)
            {
                yield break;
            }

            var stack = new Stack<DependencyObject>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                if (!ReferenceEquals(current, root) && current is T)
                {
                    yield return (T)current;
                }

                if (!(current is Visual))
                {
                    continue;
                }

                int count = VisualTreeHelper.GetChildrenCount(current);
                for (int i = count - 1; i >= 0; i--)
                {
                    stack.Push(VisualTreeHelper.GetChild(current, i));
                }
            }
        }

        public static string Describe(object element)
        {
            var fe = element as FrameworkElement;
            if (fe == null)
            {
                return element == null ? "null" : element.GetType().Name;
            }

            var text = fe.GetType().Name;
            if (!string.IsNullOrEmpty(fe.Name))
            {
                text += "#" + fe.Name;
            }

            var content = fe is ContentControl ? ((ContentControl)fe).Content : null;
            if (content is string)
            {
                text += " '" + content + "'";
            }
            else if (fe is TextBox)
            {
                var t = ((TextBox)fe).Text ?? string.Empty;
                text += " '" + (t.Length > 30 ? t.Substring(0, 30) + "..." : t) + "'";
            }
            else if (fe.DataContext != null && (fe is ListBoxItem || fe is ComboBoxItem || fe is MenuItem))
            {
                var dc = fe.DataContext.ToString();
                text += " [" + (dc.Length > 40 ? dc.Substring(0, 40) : dc) + "]";
            }

            var listItem = fe as ListBoxItem;
            if (listItem != null)
            {
                var list = ItemsControl.ItemsControlFromItemContainer(listItem);
                var host = GetItemsHost(listItem);
                text += " #" + (list == null ? -1 : list.ItemContainerGenerator.IndexFromContainer(listItem))
                    + " in " + (host == null ? "?" : host.GetType().Name);
            }

            return text;
        }

        #endregion

        /// <summary>
        /// A thick rounded outline drawn around the element the controller is on.
        /// </summary>
        private class FocusAdorner : Adorner
        {
            private static readonly Pen outer = CreatePen(Color.FromRgb(0xFF, 0x8C, 0x1A), 3);
            private static readonly Pen inner = CreatePen(Color.FromArgb(0xB0, 0, 0, 0), 1);

            public FocusAdorner(UIElement element) : base(element)
            {
                IsHitTestVisible = false;
            }

            private static Pen CreatePen(Color color, double width)
            {
                var pen = new Pen(new SolidColorBrush(color), width);
                pen.Freeze();
                return pen;
            }

            protected override void OnRender(DrawingContext drawingContext)
            {
                var size = AdornedElement.RenderSize;
                var rect = new Rect(-3, -3, size.Width + 6, size.Height + 6);
                drawingContext.DrawRoundedRectangle(null, outer, rect, 4, 4);
                rect.Inflate(-2, -2);
                drawingContext.DrawRoundedRectangle(null, inner, rect, 3, 3);
            }
        }
    }
}
