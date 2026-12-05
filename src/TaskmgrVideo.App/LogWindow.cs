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

        var status = new Forms.StatusStrip { SizingGrip = false };
        _counter = new Forms.ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        status.Items.Add(_counter);

        Controls.Add(_text);
        Controls.Add(buttons);
        Controls.Add(status);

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
        foreach (var entry in DebugLog.Snapshot())
        {
            builder.Append(entry.Format()).Append(Environment.NewLine);
        }

        _text.Text = builder.ToString();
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