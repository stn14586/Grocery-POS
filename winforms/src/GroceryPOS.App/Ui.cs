using GroceryPOS.Core;

namespace GroceryPOS.App;

/// <summary>Shared look: colours, fonts and small builders (same look as vvmbill's Ui.cs).</summary>
static class Ui
{
    public static readonly Color Brand = Color.FromArgb(0, 121, 140);
    public static readonly Color BrandDark = Color.FromArgb(0, 84, 97);
    public static readonly Color Paper = Color.FromArgb(246, 248, 249);
    public static readonly Color Ink = Color.FromArgb(28, 33, 38);
    public static readonly Color Muted = Color.FromArgb(96, 106, 115);
    public static readonly Color Line = Color.FromArgb(214, 220, 225);
    public static readonly Color Good = Color.FromArgb(22, 128, 61);
    public static readonly Color Bad = Color.FromArgb(190, 30, 45);
    public static readonly Color Warn = Color.FromArgb(230, 120, 0);
    public static readonly Color Amber = Color.FromArgb(255, 246, 214);

    public static Font F(float size, FontStyle style = FontStyle.Regular) => new("Segoe UI", size, style);

    public static Label Label(string text, float size = 11, FontStyle style = FontStyle.Regular, Color? color = null) => new()
    {
        Text = text, AutoSize = true, Font = F(size, style), ForeColor = color ?? Ink, BackColor = Color.Transparent
    };

    public static TextBox Box(float size = 16, int width = 140) => new() { Font = F(size), Width = width, BorderStyle = BorderStyle.FixedSingle };

    public static Button Button(string text, Color back, int width = 150, int height = 46) => new()
    {
        Text = text, Width = width, Height = height, FlatStyle = FlatStyle.Flat, BackColor = back,
        ForeColor = Color.White, Font = F(11, FontStyle.Bold), Cursor = Cursors.Hand, TabStop = false,
        FlatAppearance = { BorderSize = 0 }
    };

    public static string Rs(double v) => v.ToString("0.00");

    /// <summary>Accepts "12", "12.5", "0.250". Null if not a number.</summary>
    public static double? Num(string s) =>
        double.TryParse(s.Trim(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;

    public static void Error(IWin32Window? owner, string message) =>
        MessageBox.Show(owner, message, "Grocery POS", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    /// <summary>Sets a big amount and shrinks the font until it fits the label's width.</summary>
    public static void FitText(Label l, string text, float maxPt)
    {
        l.Text = text;
        float pt = maxPt;
        while (pt > 10 && TextRenderer.MeasureText(text, new Font(l.Font.FontFamily, pt, l.Font.Style)).Width > l.Width - 4) pt -= 1;
        if (Math.Abs(l.Font.Size - pt) > 0.1) l.Font = new Font(l.Font.FontFamily, pt, l.Font.Style);
    }

    /// <summary>Owner PIN (settings.owner_pin) for a rate change, cancel or edit. True = allowed.</summary>
    public static bool OwnerPin(IWin32Window owner, string why)
    {
        string pin;
        using (var con = Db.Connect()) pin = Db.Settings(con).GetValueOrDefault("owner_pin", "");
        if (pin.Length == 0) return true;
        var typed = Prompt.Ask(owner, "Owner PIN", why + "\n\nType the owner PIN:", secret: true);
        if (typed == null) return false;
        if (typed == pin) return true;
        Error(owner, "The PIN is not right.");
        return false;
    }

    static readonly Dictionary<string, Form> _free = new();

    /// <summary>A window that does NOT block billing: one per key (opening it again brings it to the front).</summary>
    public static void ShowFree(string key, Form f, Action<Form>? closed = null)
    {
        if (_free.TryGetValue(key, out var open) && !open.IsDisposed)
        {
            f.Dispose();
            if (open.WindowState == FormWindowState.Minimized) open.WindowState = FormWindowState.Normal;
            open.Activate();
            return;
        }
        _free[key] = f;
        f.StartPosition = FormStartPosition.CenterScreen;
        f.ShowInTaskbar = true;
        f.FormClosed += (_, _) =>
        {
            _free.Remove(key);
            try { closed?.Invoke(f); } catch (Exception ex) { Error(f, ex.Message); }
        };
        f.Shown += (_, _) => f.Activate();
        f.Show();
    }
}

/// <summary>One-line question box.</summary>
sealed class Prompt : Form
{
    readonly TextBox _box;

    Prompt(string title, string question, string initial, bool secret)
    {
        Text = title; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent; BackColor = Color.White; KeyPreview = true;
        var q = Ui.Label(question, 12); q.Location = new Point(20, 18); q.MaximumSize = new Size(400, 0);
        int y = Math.Max(60, 18 + q.GetPreferredSize(new Size(400, 0)).Height + 10);
        ClientSize = new Size(440, y + 110);
        _box = Ui.Box(16, 400); _box.Location = new Point(20, y); _box.Text = initial; _box.UseSystemPasswordChar = secret;
        var ok = Ui.Button("OK  (Enter)", Ui.Brand, 190, 42); ok.Location = new Point(20, y + 52); ok.DialogResult = DialogResult.OK;
        var cancel = Ui.Button("Cancel  (Esc)", Ui.Muted, 190, 42); cancel.Location = new Point(230, y + 52); cancel.DialogResult = DialogResult.Cancel;
        AcceptButton = ok; CancelButton = cancel;
        Controls.AddRange([q, _box, ok, cancel]);
        Shown += (_, _) => { _box.Focus(); _box.SelectAll(); };
    }

    /// <summary>Set by the screen check: the next answers, instead of showing the box. Asked counts them.</summary>
    internal static readonly Queue<string> AutoAnswers = new();
    internal static int Asked;

    public static string? Ask(IWin32Window owner, string title, string question, string initial = "", bool secret = false)
    {
        if (AutoAnswers.Count > 0) { Asked++; return AutoAnswers.Dequeue(); }
        using var p = new Prompt(title, question, initial, secret);
        return p.ShowDialog(owner) == DialogResult.OK ? p._box.Text.Trim() : null;
    }
}

/// <summary>
/// DataGridView that hands Enter, Delete, Escape and Left/Right to the billing window instead of
/// moving by itself (vvmbill's EntryGrid). Works while a cell is being edited and when not.
/// </summary>
sealed class EntryGrid : DataGridView
{
    public event Action? EnterPressed;
    public event Action? DeletePressed;
    public event Action? EscapePressed;
    public event Action<int>? SidePressed;

    public EntryGrid() { DoubleBuffered = true; }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        switch (keyData & Keys.KeyCode)
        {
            case Keys.Enter when (keyData & (Keys.Shift | Keys.Control | Keys.Alt)) == 0:
                EnterPressed?.Invoke(); return true;
            case Keys.Escape:
                EscapePressed?.Invoke(); return true;
        }
        return base.ProcessDialogKey(keyData);
    }

    protected override bool ProcessDataGridViewKey(KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Enter: EnterPressed?.Invoke(); return true;
            case Keys.Delete: if (!IsCurrentCellInEditMode || (EditingControl?.Text.Length ?? 0) == 0) DeletePressed?.Invoke(); return true;
            case Keys.Escape: EscapePressed?.Invoke(); return true;
            case Keys.Left when SidePressed != null: SidePressed(-1); return true;
            case Keys.Right when SidePressed != null: SidePressed(+1); return true;
        }
        return base.ProcessDataGridViewKey(e);
    }
}

/// <summary>Pick one from a list: click, a number key, or ↑↓ + Enter (vvmbill's Picker).</summary>
sealed class Picker : Form
{
    readonly ListBox _list = new() { Font = Ui.F(16, FontStyle.Bold), IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle, ItemHeight = 40, DrawMode = DrawMode.OwnerDrawFixed };

    Picker(string title, string question, IList<string> items)
    {
        Text = title; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent; BackColor = Color.White; KeyPreview = true;
        var q = Ui.Label(question, 12, FontStyle.Bold, Ui.BrandDark); q.Location = new Point(20, 16); q.MaximumSize = new Size(420, 0);
        int listTop = 20 + q.GetPreferredSize(new Size(420, 0)).Height + 12, h = Math.Min(items.Count, 8) * 40 + 4;
        _list.Location = new Point(20, listTop); _list.Size = new Size(420, h);
        int n = 0;
        foreach (var i in items) _list.Items.Add($"{++n}   {i}");
        _list.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using var bg = new SolidBrush(sel ? Ui.Brand : e.Index % 2 == 0 ? Color.White : Ui.Paper);
            e.Graphics.FillRectangle(bg, e.Bounds);
            TextRenderer.DrawText(e.Graphics, _list.Items[e.Index].ToString(), _list.Font, new Rectangle(e.Bounds.X + 14, e.Bounds.Y, e.Bounds.Width - 14, e.Bounds.Height),
                                  sel ? Color.White : Ui.Ink, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        };
        _list.MouseClick += (_, e) => { if (_list.IndexFromPoint(e.Location) >= 0) DialogResult = DialogResult.OK; };
        var cancel = Ui.Button("Back  (Esc)", Ui.Muted, 180, 40); cancel.Location = new Point(20, listTop + h + 14); cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        ClientSize = new Size(460, listTop + h + 70);
        Controls.AddRange([q, _list, cancel]);
        Shown += (_, _) => { _list.Focus(); if (_list.Items.Count > 0) _list.SelectedIndex = 0; };
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (key == Keys.Enter && _list.SelectedIndex >= 0) { DialogResult = DialogResult.OK; return true; }
        int n = key is >= Keys.D1 and <= Keys.D9 ? key - Keys.D0 : key is >= Keys.NumPad1 and <= Keys.NumPad9 ? key - Keys.NumPad0 : 0;
        if (n > 0 && n <= _list.Items.Count) { _list.SelectedIndex = n - 1; DialogResult = DialogResult.OK; return true; }
        return base.ProcessCmdKey(ref msg, key);
    }

    /// <summary>Set by the screen check: answers the next Picker with this index instead of showing it.</summary>
    internal static int? AutoAnswer;

    /// <summary>The index picked, or null (Esc).</summary>
    public static int? Choose(IWin32Window owner, string title, string question, IList<string> items)
    {
        if (AutoAnswer is { } a) { AutoAnswer = null; return a; }
        using var p = new Picker(title, question, items);
        return p.ShowDialog(owner) == DialogResult.OK && p._list.SelectedIndex >= 0 ? p._list.SelectedIndex : null;
    }
}
