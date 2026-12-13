using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using VokalEdit.Core.Model;
using VokalEdit.Core.Pitch;

namespace VokalEdit.App.Controls;

public sealed class LyricEditEventArgs : EventArgs
{
    public LyricEditEventArgs(Note note, Point position)
    {
        Note = note;
        Position = position;
    }

    public Note Note { get; }

    /// <summary>Position of the note in the piano roll control.</summary>
    public Point Position { get; }
}

public sealed class AddNoteEventArgs : EventArgs
{
    public AddNoteEventArgs(double blicks, int pitch)
    {
        Blicks = blicks;
        Pitch = pitch;
    }

    public double Blicks { get; }
    public int Pitch { get; }
}

/// <summary>
/// The piano roll: keyboard, beat ruler, note blocks and the pitch curve.
/// It scrolls and zooms on its own and reports edits to the window.
/// </summary>
public sealed class PianoRoll : FrameworkElement
{
    public const double KeyboardWidth = 66;
    public const double RulerHeight = 26;

    private static readonly Brush WhiteKeyBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF4)));
    private static readonly Brush BlackKeyBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x22)));
    private static readonly Pen KeyBorderPen = FreezePen(new Pen(new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8)), 1));
    private static readonly Brush KeyLabelBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x44)));

    private Song _song = new();
    private SongTrack? _track;
    private PitchTrack? _pitchTrack;
    private PitchCurve? _externalPitch;
    private Note? _selected;

    private double _pixelsPerQuarter = 72;
    private double _keyHeight = 18;
    private int _lowPitch = 48;
    private int _highPitch = 84;

    private double _offsetX;
    private double _offsetY;
    private double _playheadBlicks;

    private Note? _dragNote;
    private DragMode _dragMode;
    private Point _dragStart;
    private long _dragStartBlicks;
    private long _dragStartDuration;
    private int _dragStartPitch;
    private bool _dragMoved;

    public PianoRoll()
    {
        Focusable = true;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
    }

    public event EventHandler<Note?>? SelectionChanged;
    public event EventHandler? Edited;
    public event EventHandler? DeleteRequested;
    public event EventHandler<LyricEditEventArgs>? LyricEditRequested;
    public event EventHandler<AddNoteEventArgs>? AddNoteRequested;
    public event EventHandler? ViewportChanged;

    public static long SnapInterval => (long)(TempoMap.BlicksPerQuarter / 4); // sixteenth note

    public Note? SelectedNote => _selected;

    public SongTrack? Track => _track;

    public double PixelsPerQuarter
    {
        get => _pixelsPerQuarter;
        set
        {
            _pixelsPerQuarter = Math.Clamp(value, 16, 320);
            UpdateMetrics();
            InvalidateVisual();
        }
    }

    public double KeyHeight
    {
        get => _keyHeight;
        set
        {
            _keyHeight = Math.Clamp(value, 10, 40);
            UpdateMetrics();
            InvalidateVisual();
        }
    }

    public double PlayheadBlicks
    {
        get => _playheadBlicks;
        set
        {
            if (Math.Abs(_playheadBlicks - value) < 1)
            {
                return;
            }

            _playheadBlicks = value;
            InvalidateVisual();
        }
    }

    public double OffsetX => _offsetX;

    public double OffsetY => _offsetY;

    public double ViewportWidth => Math.Max(0, ActualWidth - KeyboardWidth);

    public double ViewportHeight => Math.Max(0, ActualHeight - RulerHeight);

    public double ScrollableWidth => Math.Max(0, ContentWidth - ViewportWidth);

    public double ScrollableHeight => Math.Max(0, ContentHeight - ViewportHeight);

    public double ContentWidth => Math.Max(1, _song.DisplayLengthBlicks / TempoMap.BlicksPerQuarter * _pixelsPerQuarter + _pixelsPerQuarter * 2);

    public double ContentHeight => Math.Max(1, (_highPitch - _lowPitch + 1) * _keyHeight);

    public void SetSong(Song song, SongTrack? track, bool resetView)
    {
        _song = song;
        _track = track;
        _selected = null;
        _externalPitch = null;
        _pitchTrack = track is null ? null : new PitchTrack(track, song.Tempo);
        RecomputePitchRange();

        if (resetView)
        {
            _offsetX = 0;
            _offsetY = DefaultVerticalOffset();
        }

        UpdateMetrics();
        InvalidateVisual();
        SelectionChanged?.Invoke(this, null);
    }

    public void SetTrack(SongTrack? track)
    {
        _track = track;
        _selected = null;
        _pitchTrack = track is null ? null : new PitchTrack(track, _song.Tempo);
        RecomputePitchRange();
        UpdateMetrics();
        InvalidateVisual();
        SelectionChanged?.Invoke(this, null);
    }

    public void RefreshNotes()
    {
        _pitchTrack = _track is null ? null : new PitchTrack(_track, _song.Tempo);
        RecomputePitchRange();
        UpdateMetrics();
        InvalidateVisual();
    }

    /// <summary>Draws an absolute pitch curve (in semitones) instead of the track curve.</summary>
    public void SetExternalPitchCurve(PitchCurve? curve)
    {
        _externalPitch = curve;
        InvalidateVisual();
    }

    public void SelectNote(Note? note)
    {
        if (ReferenceEquals(_selected, note))
        {
            return;
        }

        _selected = note;
        InvalidateVisual();
        SelectionChanged?.Invoke(this, note);
    }

    public void SetOffsets(double x, double y)
    {
        double clampedX = Math.Clamp(x, 0, ScrollableWidth);
        double clampedY = Math.Clamp(y, 0, ScrollableHeight);
        if (Math.Abs(clampedX - _offsetX) < 0.01 && Math.Abs(clampedY - _offsetY) < 0.01)
        {
            return;
        }

        _offsetX = clampedX;
        _offsetY = clampedY;
        ViewportChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    public void Zoom(int direction)
    {
        double old = _pixelsPerQuarter;
        PixelsPerQuarter = direction > 0 ? old * 1.25 : old / 1.25;

        // Keep the left edge in place, but never scroll before zero.
        SetOffsets(_offsetX, _offsetY);
    }

    public void EnsurePlayheadVisible()
    {
        double x = _playheadBlicks / TempoMap.BlicksPerQuarter * _pixelsPerQuarter;
        if (x < _offsetX || x > _offsetX + ViewportWidth - 40)
        {
            SetOffsets(Math.Max(0, x - ViewportWidth * 0.25), _offsetY);
        }
    }

    public static long SnapBlicks(double blicks)
    {
        long interval = SnapInterval;
        long snapped = (long)Math.Round(blicks / interval) * interval;
        return Math.Max(0, snapped);
    }

    public void SnapToStart()
    {
        SetOffsets(0, DefaultVerticalOffset());
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateMetrics();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var panelBrush = ResourceBrush("LayerFillColorDefaultBrush", Color.FromRgb(0xF9, 0xF9, 0xF9));
        var backgroundBrush = ResourceBrush("ApplicationBackgroundBrush", Colors.White);
        dc.DrawRectangle(backgroundBrush, null, new Rect(0, 0, width, height));

        var rollArea = new Rect(KeyboardWidth, RulerHeight, Math.Max(0, width - KeyboardWidth), Math.Max(0, height - RulerHeight));
        dc.DrawRectangle(panelBrush, null, rollArea);

        dc.PushClip(new RectangleGeometry(rollArea));
        DrawPitchRows(dc, rollArea);
        DrawGrid(dc, rollArea);
        DrawNotes(dc, rollArea);
        DrawPitchCurve(dc, rollArea);
        DrawPlayhead(dc, rollArea);
        dc.Pop();

        DrawRuler(dc, rollArea);
        DrawKeyboard(dc, height);

        // Frame around the roll.
        var framePen = new Pen(ResourceBrush("ControlStrokeColorDefaultBrush", Color.FromRgb(0xDD, 0xDD, 0xDD)), 1);
        dc.DrawRectangle(null, framePen, new Rect(0.5, 0.5, width - 1, height - 1));
        dc.DrawLine(framePen, new Point(KeyboardWidth, 0), new Point(KeyboardWidth, height));
        dc.DrawLine(framePen, new Point(0, RulerHeight), new Point(width, RulerHeight));
        dc.DrawLine(framePen, new Point(0, RulerHeight), new Point(KeyboardWidth, RulerHeight));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        Point position = e.GetPosition(this);
        if (!IsInRoll(position))
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            var hit = HitTestNote(position);
            if (hit is not null)
            {
                SelectNote(hit);
                var rect = NoteRect(hit);
                LyricEditRequested?.Invoke(this, new LyricEditEventArgs(hit, new Point(rect.X, rect.Y)));
            }
            else
            {
                AddNoteRequested?.Invoke(this, new AddNoteEventArgs(BlicksFromX(position.X), PitchFromY(position.Y)));
            }

            e.Handled = true;
            return;
        }

        var note = HitTestNote(position);
        if (note is null)
        {
            SelectNote(null);
            return;
        }

        SelectNote(note);
        _dragNote = note;
        _dragMode = Math.Abs(position.X - NoteRect(note).Right) <= 8 ? DragMode.Resize : DragMode.Move;
        _dragStart = position;
        _dragStartBlicks = note.Start;
        _dragStartDuration = note.Duration;
        _dragStartPitch = note.Pitch;
        _dragMoved = false;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point position = e.GetPosition(this);

        if (_dragNote is null)
        {
            Cursor = IsInRoll(position) && HitTestNote(position) is not null ? Cursors.Hand : Cursors.Arrow;
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndDrag();
            return;
        }

        double deltaX = position.X - _dragStart.X;
        double deltaY = position.Y - _dragStart.Y;
        if (!_dragMoved && Math.Abs(deltaX) + Math.Abs(deltaY) < 2)
        {
            return;
        }

        _dragMoved = true;
        double blicksPerPixel = TempoMap.BlicksPerQuarter / _pixelsPerQuarter;

        if (_dragMode == DragMode.Move)
        {
            long start = SnapBlicks(_dragStartBlicks + deltaX * blicksPerPixel);
            int pitch = Math.Clamp(_dragStartPitch + (int)Math.Round(-deltaY / _keyHeight), _lowPitch, _highPitch);
            _dragNote.Start = Math.Max(0, start);
            _dragNote.Pitch = pitch;
        }
        else
        {
            long duration = SnapBlicks(_dragStartDuration + deltaX * blicksPerPixel);
            _dragNote.Duration = Math.Max(SnapInterval, duration);
        }

        Edited?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        EndDrag();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);

        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            Zoom(e.Delta > 0 ? 1 : -1);
        }
        else if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            SetOffsets(_offsetX - e.Delta * 0.6, _offsetY);
        }
        else
        {
            SetOffsets(_offsetX, _offsetY - e.Delta * 0.6);
        }

        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Delete)
        {
            DeleteRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && _selected is not null)
        {
            _selected.Pitch = Math.Min(127, _selected.Pitch + 1);
            Edited?.Invoke(this, EventArgs.Empty);
            InvalidateVisual();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && _selected is not null)
        {
            _selected.Pitch = Math.Max(0, _selected.Pitch - 1);
            Edited?.Invoke(this, EventArgs.Empty);
            InvalidateVisual();
            e.Handled = true;
        }
    }

    private void EndDrag()
    {
        if (_dragNote is not null && IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        _dragNote = null;
    }

    private double DefaultVerticalOffset()
    {
        if (_track is null || _track.Notes.Count == 0)
        {
            return Math.Max(0, (_highPitch - 72) * _keyHeight);
        }

        int highest = _track.Notes.Max(n => n.Pitch);
        return Math.Max(0, (_highPitch - highest - 2) * _keyHeight);
    }

    private void RecomputePitchRange()
    {
        int low = 48;
        int high = 83;

        if (_track is not null && _track.Notes.Count > 0)
        {
            low = _track.Notes.Min(n => n.Pitch) - 3;
            high = _track.Notes.Max(n => n.Pitch) + 3;
        }

        low = Math.Clamp(low, 0, 119);
        high = Math.Clamp(high, low + 11, 127);
        _lowPitch = low;
        _highPitch = high;
    }

    private void UpdateMetrics()
    {
        _offsetX = Math.Clamp(_offsetX, 0, ScrollableWidth);
        _offsetY = Math.Clamp(_offsetY, 0, ScrollableHeight);
        ViewportChanged?.Invoke(this, EventArgs.Empty);
    }

    private void DrawPitchRows(DrawingContext dc, Rect area)
    {
        for (int pitch = _highPitch; pitch >= _lowPitch; pitch--)
        {
            double y = YFromPitch(pitch);
            if (y > area.Bottom || y + _keyHeight < area.Top)
            {
                continue;
            }

            if (PitchNames.IsBlackKey(pitch))
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(14, 0, 0, 0)), null, new Rect(area.Left, y, area.Width, _keyHeight));
            }

            if (pitch % 12 == 0)
            {
                var pen = new Pen(ResourceBrush("ControlStrokeColorDefaultBrush", Color.FromRgb(0xE4, 0xE4, 0xE4)), 1);
                dc.DrawLine(pen, new Point(area.Left, y + _keyHeight), new Point(area.Right, y + _keyHeight));
            }
        }
    }

    private void DrawGrid(DrawingContext dc, Rect area)
    {
        long beat = (long)TempoMap.BlicksPerQuarter;
        double beatsPerBar = Math.Max(1, _song.BeatsPerMeasure);
        long bar = (long)(beat * beatsPerBar);
        long step = SnapInterval;

        double leftBlicks = _offsetX / _pixelsPerQuarter * TempoMap.BlicksPerQuarter;
        double rightBlicks = leftBlicks + area.Width / _pixelsPerQuarter * TempoMap.BlicksPerQuarter;
        long first = Math.Max(0, (long)(leftBlicks / step) * step);

        var beatPen = new Pen(ResourceBrush("ControlStrokeColorDefaultBrush", Color.FromRgb(0xE0, 0xE0, 0xE0)), 1);
        var barPen = new Pen(ResourceBrush("TextFillColorSecondaryBrush", Color.FromRgb(0x99, 0x99, 0x99)), 1.4);
        var subPen = new Pen(new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)), 1);

        for (long position = first; position <= rightBlicks + step; position += step)
        {
            double x = XFromBlicks(position);
            if (x < area.Left - 1 || x > area.Right + 1)
            {
                continue;
            }

            bool isBar = bar > 0 && position % bar == 0;
            bool isBeat = position % beat == 0;
            var pen = isBar ? barPen : isBeat ? beatPen : subPen;
            dc.DrawLine(pen, new Point(x, area.Top), new Point(x, area.Bottom));
        }

        // Center line of every pitch row, very faint.
        var rowPen = new Pen(new SolidColorBrush(Color.FromArgb(22, 0, 0, 0)), 1);
        for (int pitch = _lowPitch; pitch <= _highPitch; pitch++)
        {
            double y = YFromPitch(pitch) + _keyHeight - 0.5;
            dc.DrawLine(rowPen, new Point(area.Left, y), new Point(area.Right, y));
        }
    }

    private void DrawNotes(DrawingContext dc, Rect area)
    {
        if (_track is null)
        {
            return;
        }

        var borderPen = new Pen(ResourceBrush("ControlStrokeColorDefaultBrush", Color.FromRgb(0x88, 0x88, 0x88)), 1);
        var selectedPen = new Pen(ResourceBrush("AccentFillColorDefaultBrush", Color.FromRgb(0x00, 0x67, 0xC0)), 2.2);

        foreach (var note in _track.Notes)
        {
            var rect = NoteRect(note);
            if (rect.Right < area.Left || rect.Left > area.Right || rect.Bottom < area.Top || rect.Top > area.Bottom)
            {
                continue;
            }

            bool selected = ReferenceEquals(note, _selected);
            Color color = ParseColor(_track.Color);
            var fill = new SolidColorBrush(color);
            fill.Freeze();

            var draw = Rect.Inflate(rect, -0.5, -0.5);
            dc.DrawRoundedRectangle(fill, selected ? selectedPen : borderPen, draw, 4, 4);

            if (selected && draw.Width > 7 && draw.Height > 5)
            {
                var inner = new Pen(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), 1);
                dc.DrawRoundedRectangle(null, inner, Rect.Inflate(draw, -2, -2), 3, 3);
            }

            double width = draw.Width;
            if (width > 16 && !string.IsNullOrEmpty(note.Lyric))
            {
                var text = MakeText(note.Lyric, 10.5, ContrastBrush(color));
                double x = draw.X + 4;
                double y = draw.Y + (draw.Height - text.Height) / 2;
                if (text.Width > draw.Width - 8)
                {
                    dc.PushClip(new RectangleGeometry(draw));
                    dc.DrawText(text, new Point(x, y));
                    dc.Pop();
                }
                else
                {
                    dc.DrawText(text, new Point(x, y));
                }
            }
        }
    }

    private void DrawPitchCurve(DrawingContext dc, Rect area)
    {
        if (_externalPitch is null && (_pitchTrack is null || _track is null || _track.Notes.Count == 0))
        {
            return;
        }

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            bool started = false;
            double yMin = area.Top - _keyHeight;
            double yMax = area.Bottom + _keyHeight;

            for (double x = area.Left; x <= area.Right; x += 2)
            {
                double blicks = (x - area.Left + _offsetX) / _pixelsPerQuarter * TempoMap.BlicksPerQuarter;
                double pitch = _externalPitch is not null
                    ? _externalPitch.Evaluate(blicks)
                    : _pitchTrack!.GetPitch(blicks);
                double y = YFromPitch(pitch);
                if (y < yMin || y > yMax)
                {
                    started = false;
                    continue;
                }

                if (!started)
                {
                    context.BeginFigure(new Point(x, y), false, false);
                    started = true;
                }
                else
                {
                    context.LineTo(new Point(x, y), true, false);
                }
            }
        }

        geometry.Freeze();
        var accent = ResourceBrush("AccentFillColorDefaultBrush", Color.FromRgb(0x00, 0x67, 0xC0));
        var pen = new Pen(accent, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, pen, geometry);
    }

    private void DrawPlayhead(DrawingContext dc, Rect area)
    {
        double x = XFromBlicks(_playheadBlicks);
        if (x < area.Left || x > area.Right)
        {
            return;
        }

        var brush = ResourceBrush("SystemFillColorCriticalBrush", Color.FromRgb(0xC4, 0x2B, 0x1C));
        var pen = new Pen(brush, 1.8);
        dc.DrawLine(pen, new Point(x, area.Top), new Point(x, area.Bottom));
        var head = new StreamGeometry();
        using (var context = head.Open())
        {
            context.BeginFigure(new Point(x - 5, area.Top), true, true);
            context.LineTo(new Point(x + 5, area.Top), true, false);
            context.LineTo(new Point(x, area.Top + 7), true, false);
        }

        head.Freeze();
        dc.DrawGeometry(brush, null, head);
    }

    private void DrawRuler(DrawingContext dc, Rect area)
    {
        var background = ResourceBrush("CardBackgroundFillColorDefaultBrush", Color.FromRgb(0xFA, 0xFA, 0xFA));
        dc.DrawRectangle(background, null, new Rect(0, 0, area.Right, RulerHeight));

        long bar = (long)(TempoMap.BlicksPerQuarter * Math.Max(1, _song.BeatsPerMeasure));
        double leftBlicks = _offsetX / _pixelsPerQuarter * TempoMap.BlicksPerQuarter;
        long firstBar = bar > 0 ? Math.Max(0, (long)(leftBlicks / bar)) : 0;
        var textBrush = ResourceBrush("TextFillColorSecondaryBrush", Color.FromRgb(0x66, 0x66, 0x66));

        dc.PushClip(new RectangleGeometry(new Rect(KeyboardWidth, 0, Math.Max(0, area.Right - KeyboardWidth), RulerHeight)));
        for (long position = firstBar * bar; XFromBlicks(position) <= area.Right + 10; position += bar)
        {
            double x = XFromBlicks(position);
            if (x < KeyboardWidth - 10)
            {
                continue;
            }

            dc.DrawLine(new Pen(textBrush, 1), new Point(x, RulerHeight - 7), new Point(x, RulerHeight));
            int barNumber = bar > 0 ? (int)(position / bar) + 1 : 1;
            var label = MakeText(barNumber.ToString(CultureInfo.InvariantCulture), 10, textBrush);
            dc.DrawText(label, new Point(x + 4, (RulerHeight - label.Height) / 2 - 2));
        }

        dc.Pop();

        var caption = MakeText("Key", 10, textBrush);
        dc.DrawText(caption, new Point(KeyboardWidth - caption.Width - 8, (RulerHeight - caption.Height) / 2));
        dc.DrawLine(new Pen(textBrush, 1), new Point(KeyboardWidth - 2, RulerHeight - 6), new Point(KeyboardWidth - 2, RulerHeight));
    }

    private void DrawKeyboard(DrawingContext dc, double height)
    {
        dc.PushClip(new RectangleGeometry(new Rect(0, RulerHeight, KeyboardWidth, Math.Max(0, height - RulerHeight))));
        dc.DrawRectangle(WhiteKeyBrush, null, new Rect(0, RulerHeight, KeyboardWidth, Math.Max(0, height - RulerHeight)));

        for (int pitch = _highPitch; pitch >= _lowPitch; pitch--)
        {
            double y = YFromPitch(pitch);
            if (y > height || y + _keyHeight < RulerHeight)
            {
                continue;
            }

            bool black = PitchNames.IsBlackKey(pitch);
            double keyWidth = black ? KeyboardWidth * 0.62 : KeyboardWidth - 1;
            var rect = new Rect(0, y, keyWidth, _keyHeight);
            dc.DrawRectangle(black ? BlackKeyBrush : WhiteKeyBrush, KeyBorderPen, rect);

            if (!black && pitch % 12 == 0)
            {
                var label = MakeText(PitchNames.Name(pitch), 9.5, KeyLabelBrush);
                dc.DrawText(label, new Point(KeyboardWidth - label.Width - 5, y + (_keyHeight - label.Height) / 2));
            }
        }

        dc.Pop();
        dc.DrawRectangle(ResourceBrush("CardBackgroundFillColorDefaultBrush", Color.FromRgb(0xFA, 0xFA, 0xFA)), null, new Rect(0, 0, KeyboardWidth, RulerHeight));
    }

    private Rect NoteRect(Note note)
    {
        double x = XFromBlicks(note.Start);
        double width = Math.Max(4, note.Duration / TempoMap.BlicksPerQuarter * _pixelsPerQuarter - 1);
        return new Rect(x, YFromPitch(note.Pitch) + 1, width, Math.Max(4, _keyHeight - 2));
    }

    private Note? HitTestNote(Point position)
    {
        if (_track is null)
        {
            return null;
        }

        for (int i = _track.Notes.Count - 1; i >= 0; i--)
        {
            var note = _track.Notes[i];
            if (NoteRect(note).Contains(position))
            {
                return note;
            }
        }

        return null;
    }

    private bool IsInRoll(Point position) =>
        position.X >= KeyboardWidth && position.Y >= RulerHeight && position.X <= ActualWidth && position.Y <= ActualHeight;

    private double XFromBlicks(double blicks) =>
        KeyboardWidth + blicks / TempoMap.BlicksPerQuarter * _pixelsPerQuarter - _offsetX;

    private double YFromPitch(double pitch) =>
        RulerHeight + (_highPitch - pitch) * _keyHeight - _offsetY;

    private double BlicksFromX(double x) =>
        Math.Max(0, (x - KeyboardWidth + _offsetX) / _pixelsPerQuarter * TempoMap.BlicksPerQuarter);

    private int PitchFromY(double y) =>
        Math.Clamp(_highPitch - (int)Math.Floor((y - RulerHeight + _offsetY) / _keyHeight), 0, 127);

    private FormattedText MakeText(string text, double size, Brush brush)
    {
        return new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface("Segoe UI"),
            size,
            brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }

    private Brush ResourceBrush(string key, Color fallback)
    {
        if (TryFindResource(key) is Brush local)
        {
            return local;
        }

        if (Application.Current?.TryFindResource(key) is Brush application)
        {
            return application;
        }

        return new SolidColorBrush(fallback);
    }

    private static Color ParseColor(string? text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            try
            {
                var converted = ColorConverter.ConvertFromString(text.Trim());
                if (converted is Color color)
                {
                    return Color.FromArgb(235, color.R, color.G, color.B);
                }
            }
            catch (FormatException)
            {
                // fall through to the default
            }
        }

        return Color.FromArgb(235, 0x4C, 0xC2, 0xFF);
    }

    private static Brush ContrastBrush(Color background)
    {
        double luminance = (0.299 * background.R + 0.587 * background.G + 0.114 * background.B) / 255.0;
        return luminance > 0.6
            ? Freeze(new SolidColorBrush(Color.FromRgb(0x10, 0x10, 0x10)))
            : Freeze(new SolidColorBrush(Colors.White));
    }

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    private static Pen FreezePen(Pen pen)
    {
        pen.Freeze();
        return pen;
    }

    private enum DragMode
    {
        Move,
        Resize
    }
}
