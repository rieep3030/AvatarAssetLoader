using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AvatarAssetLoader.Views;

/// <summary>一覧をホイールクリックすると、ブラウザと同じように、押した場所からマウスを離した向きへ送り続ける。</summary>
/// <remarks>動かさずに放すと送ったままになり、次に何かを押すと止まる。押したまま動かしたときは、放すと止まる。</remarks>
public sealed class AutoScroll
{
    private const double Slack = 12; // 押した場所からこの距離までは送らない

    private readonly ListBox _list;
    private readonly Control _mark;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(15) };
    private readonly Stopwatch _elapsed = new();
    private ScrollViewer? _viewer; // 送っている間だけ入れる
    private Point _start;
    private Point _position;
    private bool _held; // ホイールを押したままにしている
    private bool _moved; // 送る距離まで動かした
    private bool _ignoring; // 止めるために押したボタンを、放すまで

    /// <param name="mark">送っている間、押した場所に出す印。一覧と同じ場所に左上ぞろえで重ねておく。</param>
    public AutoScroll(Window window, ListBox list, Control mark)
    {
        _list = list;
        _mark = mark;
        _timer.Tick += (_, _) => Scroll();
        // 一覧の外を押したときにも止めるため、画面全体で受け取る
        window.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.PointerWheelChangedEvent, (_, _) => Stop(), RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.KeyDownEvent, (_, e) => { if (Stop() && e.Key == Key.Escape) e.Handled = true; }, RoutingStrategies.Tunnel);
        window.Deactivated += (_, _) => Stop();
    }

    public bool IsActive => _viewer is not null;

    /// <summary>止めるために押したクリックの途中か。押した場所のものには働かせない。</summary>
    public bool IsIgnoringClick => _ignoring;

    public bool Stop()
    {
        if (!IsActive) return false;
        _timer.Stop();
        _viewer = null;
        _mark.IsVisible = false;
        return true;
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        _ignoring = Stop();
        if (_ignoring) { e.Handled = true; return; }
        if (e.Pointer.Type != PointerType.Mouse || !e.GetCurrentPoint(_list).Properties.IsMiddleButtonPressed) return;
        if (e.Source is not Visual source || !_list.IsVisualAncestorOf(source) || source.FindAncestorOfType<ScrollBar>(includeSelf: true) is not null) return;
        if (_list.FindDescendantOfType<ScrollViewer>() is not { } viewer || viewer.Extent.Height <= viewer.Viewport.Height) return;

        _viewer = viewer;
        _start = _position = e.GetPosition(_list);
        (_held, _moved) = (true, false);
        _mark.Margin = new Thickness(_start.X - _mark.Width / 2, _start.Y - _mark.Height / 2, 0, 0);
        _mark.IsVisible = true;
        _elapsed.Restart();
        _timer.Start();
        e.Handled = true;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (!IsActive) return;
        // ホイールを押したまま別のボタンを押すと、押した知らせではなく、動いた知らせとしてここに届く
        var buttons = e.GetCurrentPoint(_list).Properties;
        if (buttons.IsLeftButtonPressed || buttons.IsRightButtonPressed || buttons.IsXButton1Pressed || buttons.IsXButton2Pressed)
        {
            _ignoring = Stop();
            return;
        }
        _position = e.GetPosition(_list);
        _moved |= Math.Abs(_position.Y - _start.Y) > Slack;
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_ignoring)
        {
            e.Handled = true;
            Dispatcher.UIThread.Post(() => _ignoring = false); // クリックの知らせは、この後に届く
        }
        else if (IsActive && _held)
        {
            _held = false;
            if (_moved) Stop();
        }
    }

    private void Scroll()
    {
        var seconds = Math.Min(_elapsed.Elapsed.TotalSeconds, 0.1); // 画面が一瞬止まった後に、大きく飛ばない
        _elapsed.Restart();
        var distance = _position.Y - _start.Y;
        if (_viewer is not { } viewer || Math.Abs(distance) <= Slack) return;
        // 離すほど速くする。100離すと1秒に約330、300離すと約1950進む
        var speed = Math.Sign(distance) * Math.Pow(Math.Abs(distance) - Slack, 1.5) * 0.4;
        viewer.Offset = viewer.Offset.WithY(Math.Clamp(viewer.Offset.Y + speed * seconds, 0, Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height)));
    }
}
