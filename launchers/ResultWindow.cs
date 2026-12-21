using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

// One modeless, non-activating window per engine, also for GUIs which hide
// UCI "info string". Closing it suppresses further windows until engine reload.
internal sealed class ResultWindow {
    private volatile string card;
    private bool started;

    internal void Update(string text) {
        card = text;
        if (started || text == null) return;
        started = true;
        var thread = new Thread(Run) { IsBackground = true, Name = "Endgame result" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private sealed class PanelForm : Form {
        protected override bool ShowWithoutActivation { get { return true; } }
    }

    private void Run() {
        try {
            using (var form = new PanelForm())
            using (var timer = new System.Windows.Forms.Timer()) {
#if STOCKFISH
                form.Text = "Stockfish 19   |   Syzygy";
#else
                form.Text = "Lc0   |   Syzygy";
#endif
                form.StartPosition = FormStartPosition.Manual;
                var area = Screen.PrimaryScreen.WorkingArea;
                form.MinimumSize = new Size(390,225);
                form.Size = new Size(Math.Min(615,area.Width),Math.Min(320,area.Height));
                form.Location = new Point(area.Right-form.Width-16,area.Bottom-form.Height-16);
                form.BackColor = Color.White;
                var title = new Label {
                    Dock = DockStyle.Top, Height = 42, BackColor = Color.FromArgb(22,67,65),
                    ForeColor = Color.White, Padding = new Padding(12,0,0,0),
                    Font = new Font("Segoe UI",11,FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft
                };
                var body = new TextBox {
                    Dock = DockStyle.Fill, ReadOnly = true, Multiline = true,
                    ScrollBars = ScrollBars.Vertical, BackColor = Color.White, BorderStyle = BorderStyle.None,
                    ForeColor = Color.FromArgb(22,42,55), Font = new Font("Segoe UI",11)
                };
                var content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12) };
                content.Controls.Add(body);
                form.Controls.Add(content);
                form.Controls.Add(title);
                string last = null;
                timer.Interval = 200;
                timer.Tick += delegate {
                    string next = card;
                    if (next == last) return;
                    last = next;
                    if (next == null) { form.Hide(); return; }
                    var parts = next.Split(new[] { Environment.NewLine },2,StringSplitOptions.None);
                    title.Text = parts[0];
                    body.Text = parts[1];
                    body.Select(0,0);
                    if (!form.Visible) form.Show();
                };
                form.FormClosed += delegate { Application.ExitThread(); };
                timer.Start();
                Application.Run();
            }
        } catch (Exception) { /* Headless use still has the report and UCI. */ }
    }
}
