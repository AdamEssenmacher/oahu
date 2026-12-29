using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CoreFoundation;
using Foundation;
using ObjCRuntime;
using UIKit;

namespace ReferenceApp;

// Diagnostic launches only. Observe delivery without installing a recognizer or changing the collection's delegate.
[Register("MoveWindow")]
internal sealed class MoveWindow(UIWindowScene scene, string trial) : UIWindow(scene)
{
    private readonly StringBuilder _trace = new(8192);
    private readonly Dictionary<NativeHandle, int> _cells = [];
    private UICollectionView? _list;
    private NativeHandle _finger;
    private bool _finished;
    private double _lastY;

    public override void SendEvent(UIEvent evt)
    {
        var touch = TrackedTouch(evt);
        if (touch is null)
        {
            base.SendEvent(evt);
            return;
        }

        var phase = touch.Phase;
        var point = touch.LocationInView(this);
        var lag = (NSProcessInfo.ProcessInfo.SystemUptime - touch.Timestamp) * 1000;
        Write($"touch {phase} t={touch.Timestamp:F3} lagMs={lag:F1} x={point.X:F1} y={point.Y:F1}");
        var terminal = phase is UITouchPhase.Ended or UITouchPhase.Cancelled;
        if (phase == UITouchPhase.Began)
        {
            Snapshot("start");
            Later(1800, () => { if (!_finished) Snapshot("hold"); });
            Later(6000, () => { if (!_finished) Save("no-terminal-event"); });
        }
        if (terminal) Snapshot("before-terminal", touch);

        base.SendEvent(evt);

        if (terminal)
        {
            _finished = true;
            Snapshot("after-terminal", touch);
            Later(400, () => Save("post-release"));
            // A failed test stays on screen for at least five seconds before Done.
            Later(4000, () => Save("late"));
        }
        else if (phase == UITouchPhase.Moved && Math.Abs(point.Y - _lastY) >= 24)
        {
            _lastY = point.Y;
            Snapshot("moving", touch);
        }
    }

    private UITouch? TrackedTouch(UIEvent evt)
    {
        if (_finished || evt.Type != UIEventType.Touches || evt.AllTouches is not { Count: 1 } touches
            || touches.AnyObject is not UITouch touch)
            return null;
        if (_list != null) return touch.Handle == _finger ? touch : null;

        // The sole drag starts at the first reorder handle. Ignore navigation, toolbar and task-title taps.
        if (touch.Phase != UITouchPhase.Began || touch.LocationInView(this).X < Bounds.Width * 0.75)
            return null;
        for (var view = touch.View; view != null; view = view.Superview)
        {
            if (view is not UICollectionView list) continue;
            var path = list.IndexPathForItemAtPoint(touch.LocationInView(list));
            if (path is null || list.NumberOfItemsInSection(path.Section) != 3) continue;
            _list = list;
            _finger = touch.Handle;
            Write($"begin {trial} hit={path.Section}.{path.Item}");
            return touch;
        }
        return null;
    }

    private void Snapshot(string when, UITouch? touch = null)
    {
        var list = _list!;
        Write($"{when} pending={list.HasUncommittedUpdates} drag={list.HasActiveDrag} drop={list.HasActiveDrop}");
        foreach (var gesture in touch?.GestureRecognizers ?? [])
        {
            if (gesture.State == UIGestureRecognizerState.Possible) continue;
            var kind = gesture is UIPanGestureRecognizer ? "pan" :
                gesture is UILongPressGestureRecognizer ? "longPress" : "other";
            Write($"recognizer={kind} state={gesture.State}");
        }
        foreach (var cell in list.VisibleCells)
        {
            // Give each cell a local identity, even if it switches index paths. Match y to the test's named rows.
            if (!_cells.TryGetValue(cell.Handle, out int id)) _cells.Add(cell.Handle, id = _cells.Count);
            var y = cell.ConvertPointToView(cell.Bounds.Location, this).Y;
            var path = list.IndexPathForCell(cell);
            var state = cell.ConfigurationState;
            Write($"cell={id} path={path?.Section}.{path?.Item} y={y:F1} reorder={state.Reordering} "
                + $"highlight={cell.Highlighted} selected={cell.Selected} hidden={cell.Hidden}");
        }
    }

    private static void Later(int ms, Action action) => DispatchQueue.MainQueue.DispatchAfter(
        new DispatchTime(DispatchTime.Now, TimeSpan.FromMilliseconds(ms)), action);

    private void Write(string message) => _trace.AppendLine($"{DateTime.UtcNow:HH:mm:ss.fff}Z {message}");

    private void Save(string when)
    {
        Snapshot(when);
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        File.AppendAllText(Path.Combine(folder, "touch.log"), _trace.ToString());
        _trace.Clear();
    }
}
