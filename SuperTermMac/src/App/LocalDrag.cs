using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace SuperTerm;

internal sealed partial class MainWindow
{
    private sealed class LocalDrag<T> where T : class
    {
        private sealed record Target(Func<T, Point, bool> Accept, Action<T, Point> Move, Action Hover);

        private readonly Window window;
        private readonly Action<Action> safely;
        private readonly ConditionalWeakTable<Control, Target> targets = new();
        private T source;
        private Control highlighted;
        private double originalOpacity;
        public bool IsActive => source != null;

        private readonly DispatcherTimer edgeScroll = new() { Interval = TimeSpan.FromMilliseconds(130) };
        private ScrollViewer scroll;
        private double scrollStep;

        public LocalDrag(Window window, Action<Action> safely)
        {
            this.window = window;
            this.safely = safely;
            window.AddHandler(PointerMovedEvent, (_, e) =>
            {
                if (!IsActive) return;
                var hit = FindTarget(e, updateScroll: true);
                Highlight(hit.Control);
                hit.Target?.Hover?.Invoke();
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
            window.AddHandler(PointerReleasedEvent, (_, e) =>
            {
                if (!IsActive || e.InitialPressMouseButton != MouseButton.Left) return;
                var hit = FindTarget(e);
                var item = source;
                Clear();
                e.Handled = true;
                e.Pointer.Capture(null);
                if (hit.Target != null) safely(() => hit.Target.Move(item, hit.Position));
            }, RoutingStrategies.Tunnel);
            window.PointerCaptureLost += (_, _) => Clear();
            edgeScroll.Tick += (_, _) =>
            {
                if (scroll == null) return;
                var offset = scroll.Offset;
                scroll.Offset = new Vector(offset.X, offset.Y + scrollStep);
            };
        }

        public void BindSource(Control control, T item, Func<PointerPressedEventArgs, bool> canStart = null,
            bool captureOnPress = false)
        {
            Point? origin = null;
            control.AddHandler(PointerPressedEvent, (_, e) =>
            {
                if (e.GetCurrentPoint(control).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed &&
                    e.KeyModifiers == KeyModifiers.None && (canStart == null || canStart(e)))
                {
                    origin = e.GetPosition(window);
                    if (captureOnPress) e.Pointer.Capture(control);
                }
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
            control.AddHandler(PointerReleasedEvent, (_, _) => origin = null, RoutingStrategies.Tunnel, handledEventsToo: true);
            control.PointerCaptureLost += (_, _) => origin = null;
            control.AddHandler(PointerMovedEvent, (_, e) =>
            {
                if (origin is not { } start || IsActive || !e.GetCurrentPoint(control).Properties.IsLeftButtonPressed) return;
                var delta = e.GetPosition(window) - start;
                if (Math.Abs(delta.X) < 5 && Math.Abs(delta.Y) < 5) return;
                origin = null;
                e.Handled = true;
                e.Pointer.Capture(window);
                source = item;
                var hit = FindTarget(e, updateScroll: true);
                Highlight(hit.Control);
                hit.Target?.Hover?.Invoke();
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
        }

        public void BindTarget(Control control, Func<T, Point, bool> accept,
            Action<T, Point> move, Action hover = null) => targets.Add(control, new Target(accept, move, hover));

        private (Control Control, Target Target, Point Position) FindTarget(PointerEventArgs e, bool updateScroll = false)
        {
            var hit = window.InputHitTest(e.GetPosition(window)) as Visual;
            if (updateScroll) UpdateEdgeScroll(hit, e);
            for (var visual = hit; visual != null; visual = visual.GetVisualParent())
            {
                if (visual is not Control control || !targets.TryGetValue(control, out var target)) continue;
                var position = e.GetPosition(control);
                if (target.Accept(source, position)) return (control, target, position);
                break;
            }
            return default;
        }

        private void UpdateEdgeScroll(Visual hit, PointerEventArgs e)
        {
            scroll = hit?.FindAncestorOfType<ScrollViewer>(includeSelf: true);
            scrollStep = 0;
            if (scroll != null && scroll.Extent.Height > scroll.Viewport.Height)
            {
                double y = e.GetPosition(scroll).Y;
                if (y < 12) scrollStep = -16;
                else if (y > scroll.Bounds.Height - 12) scrollStep = 16;
            }
            if (scrollStep == 0) edgeScroll.Stop();
            else if (!edgeScroll.IsEnabled) edgeScroll.Start();
        }

        private void Highlight(Control control)
        {
            if (highlighted == control) return;
            if (highlighted != null) highlighted.Opacity = originalOpacity;
            highlighted = control;
            if (control == null) return;
            originalOpacity = control.Opacity;
            control.Opacity *= 0.72;
        }

        private void Clear()
        {
            source = null;
            scroll = null;
            edgeScroll.Stop();
            Highlight(null);
        }
    }

    private static void BindPointerMenu(Control control, ContextMenu menu, Action prepare = null)
    {
        control.ContextMenu = menu;
        menu.Opening += (_, _) => prepare?.Invoke();
        control.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            // A descendant menu already handled this gesture.
            if (e.Handled) return;
            if (e.InitialPressMouseButton != MouseButton.Right &&
                !(OperatingSystem.IsMacOS() && e.InitialPressMouseButton == MouseButton.Left && e.KeyModifiers == KeyModifiers.Control))
                return;
            e.Handled = true;
            if (!menu.IsOpen) menu.Open(control);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        control.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (OperatingSystem.IsMacOS() && e.KeyModifiers == KeyModifiers.Control &&
                e.GetCurrentPoint(control).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
                e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }
}
