using System.Text;
using TaskmgrVideo.Logic;
using Forms = System.Windows.Forms;

namespace TaskmgrVideo.App;

/// <summary>
/// Plain read-only log window fed by <see cref="DebugLog"/>. Entries arrive from the
/// decoder threads, so every append is marshalled onto the UI thread.
/// </summary>
internal sealed class LogWindow : Forms.Form
{
    /// <summary>Rebuild the text box from the ring buffer once it grows past this.</summary>
    private const int MaxCharacters = 400_000;

    private readonly Forms.TextBox _text;
    private readonly Forms.CheckBox _follow;
    private readonly Forms.ToolStripStatusLabel _counter;
    private long _lastSequence;

    public LogWindow()
    {
        Text = Strings.LogWindowTitle;
        Width = 880;
        Height = 520;
        MinimumSize = new Size(480, 240);
        StartPosition = Forms.FormStartPosition.Manual;
        ShowInTaskbar = true;
        KeyPreview = true;

        _text = new Forms.TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = Forms.ScrollBars.Both,
            WordWrap = false,
            Dock = Forms.DockStyle.Fill,
            BackColor = Color.FromArgb(24, 24, 24),
            ForeColor = Color.FromArgb(220, 220, 220),
            BorderStyle = Forms.BorderStyle.None,
            Font = new Font("Consolas", 9f),
        };

        var buttons = new Forms.Panel
        {
            Dock = Forms.DockStyle.Top,
            Height = 30,
            Padding = new Forms.Padding(4),
        };

        var clear = new Forms.Button { Text = Strings.LogClear, Width = 80, Dock = Forms.DockStyle.Left };
        clear.Click += (_, _) => DebugLog.Clear();

        var copy = new Forms.Button { Text = Strings.LogCopy, Width = 80, Dock = Forms.DockStyle.Left };
        copy.Click += (_, _) => CopyAll();

        _follow = new Forms.CheckBox
        {
            Text = Strings.LogFollow,
            Checked = true,
            AutoSize = true,
            Dock = Forms.DockStyle.Left,
            Padding = new Forms.Padding(12, 6, 0, 0),
        };

        buttons.Controls.Add(_follow);
        buttons.Controls.Add(copy);
        buttons.Controls.Add(clear);

        var status = new Forms.StatusStrip { SizingGrip = false, Dock = Forms.DockStyle.Fill };
        _counter = new Forms.ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        status.Items.Add(_counter);

        // Explicit rows: an overflow dock layout would let the text box cover the buttons.
        var layout = new Forms.TableLayoutPanel
        {
            Dock = Forms.DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
        };
        layout.RowStyles.Add(new Forms.RowStyle(Forms.SizeType.Absolute, 32f));
        layout.RowStyles.Add(new Forms.RowStyle(Forms.SizeType.Percent, 100f));
        layout.RowStyles.Add(new Forms.RowStyle(Forms.SizeType.Absolute, 24f));
        layout.Controls.Add(buttons, 0, 0);
        layout.Controls.Add(_text, 0, 1);
        layout.Controls.Add(status, 0, 2);

        Controls.Add(layout);

        DebugLog.Written += OnEntry;
        DebugLog.Cleared += OnCleared;

        Reload();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Reload();
    }

    protected override void OnFormClosing(Forms.FormClosingEventArgs e)
    {
        // Closing only hides the window: the log stays useful when reopened.
        if (e.CloseReason == Forms.CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }

        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DebugLog.Written -= OnEntry;
            DebugLog.Cleared -= OnCleared;
        }

        base.Dispose(disposing);
    }

    private void OnEntry(LogEntry entry)
    {
        if (!IsHandleCreated || IsDisposed)
        {
            return;
        }

        try
        {
            BeginInvoke(new Action(() =>
            {
                if (entry.Sequence <= _lastSequence)
                {
                    // Already rendered by Reload(); avoids duplicated lines at start-up.
                    return;
                }

                _lastSequence = entry.Sequence;

                if (_text.TextLength == Strings.LogEmptyHint.Length)
                {
                    _text.Clear();
                }

                if (_text.TextLength > MaxCharacters)
                {
                    Reload();
                    return;
                }

                _text.AppendText(entry.Format() + Environment.NewLine);
                UpdateCounter();
                ScrollToEnd();
            }));
        }
        catch (Exception)
        {
            // The window is going away; dropping a line is fine.
        }
    }

    private void OnCleared()
    {
        if (!IsHandleCreated || IsDisposed)
        {
            return;
        }

        try
        {
            BeginInvoke(new Action(Reload));
        }
        catch (Exception)
        {
            // ignore
        }
    }

    private void Reload()
    {
        var builder = new StringBuilder();
        var entries = DebugLog.Snapshot();
        foreach (var entry in entries)
        {
            builder.Append(entry.Format()).Append(Environment.NewLine);
        }

        _text.Text = builder.Length == 0 ? Strings.LogEmptyHint : builder.ToString();
        _lastSequence = entries.Count == 0 ? 0 : entries[^1].Sequence;
        UpdateCounter();
        ScrollToEnd();
    }

    private void UpdateCounter()
    {
        _counter.Text = string.Format(Strings.LogCounterFormat, DebugLog.Count, DebugLog.TotalWritten);
    }

    private void ScrollToEnd()
    {
        if (!_follow.Checked)
        {
            return;
        }

        _text.SelectionStart = _text.TextLength;
        _text.SelectionLength = 0;
        _text.ScrollToCaret();
    }

    private void CopyAll()
    {
        if (_text.TextLength == 0)
        {
            return;
        }

        try
        {
            Forms.Clipboard.SetText(_text.Text);
        }
        catch (Exception)
        {
            // Clipboard can be locked by another process; ignore.
        }
    }

    protected override void OnKeyDown(Forms.KeyEventArgs e)
    {
        if (e.Control && e.KeyCode == Forms.Keys.C)
        {
            CopyAll();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }
}