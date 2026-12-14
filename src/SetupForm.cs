using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Printing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace Syniq.ChequePrinter
{
    internal sealed class Item<T>
    {
        public readonly string Text;
        public readonly T Value;
        public Item(string text, T value) { Text = text; Value = value; }
        public override string ToString() { return Text; }
    }

    /// <summary>
    /// Setup and settings: which real printer and tray the cheques go to, the leaf, the paper the printer is told,
    /// and the fine adjustment. Install / Save (which also repairs), alignment test, Uninstall.
    /// </summary>
    internal sealed class SetupForm : Form
    {
        readonly ComboBox printerBox = DropDown(380);
        readonly ComboBox binBox = DropDown(380);
        readonly TextBox addressBox = new TextBox { Width = 200 };
        readonly ComboBox feedBox = DropDown(380);
        readonly ComboBox mediaBox = DropDown(380);
        readonly ComboBox alongBox = DropDown(150);
        readonly ComboBox acrossBox = DropDown(150);
        readonly ComboBox dirXBox = DropDown(80);
        readonly ComboBox dirYBox = DropDown(80);
        readonly NumericUpDown leafW = Number(50, 300, 172);
        readonly NumericUpDown leafH = Number(30, 150, 74);
        readonly NumericUpDown moveX = Number(0, 150, 0);
        readonly NumericUpDown moveY = Number(0, 150, 0);
        readonly Label paperHint = new Label { AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Color.FromArgb(0x9A, 0x4A, 0x06), Margin = new Padding(3, 0, 3, 4), Visible = false };
        readonly ToneLabel status = new ToneLabel(Tone.Neutral) { MaximumSize = new Size(700, 0), Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(3, 10, 3, 4) };
        readonly Button installButton = new Button { AutoSize = true, Text = "Install" };
        readonly Button testButton = new Button { AutoSize = true, Text = "Print alignment test" };
        readonly Button uninstallButton = new Button { AutoSize = true, Text = "Uninstall" };
        readonly Button closeButton = new Button { AutoSize = true, Text = "Close" };

        Settings saved;
        PrinterCaps caps;
        bool loading, closeWithoutAsking;
        /// <summary>Before the first Install: the values the window opened with, and whether a test was printed.</summary>
        string initialValues;
        bool testPrinted;
        /// <summary>
        /// settings.ini as this window itself last left it (Canon text, "" = removed by its Uninstall), or null: a setup
        /// step of this window that wrote the file and then failed is not a change made "somewhere else".
        /// </summary>
        string ownWrite;
        /// <summary>Why the chosen printer cannot be used (shown until another printer is chosen), or null.</summary>
        string printerProblem;

        public SetupForm()
        {
            SuspendLayout();
            // Sizes below are for 100 % (96 dpi); with 125 / 150 % display scaling Windows grows them with the text.
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = Program.WindowTitle;
            Icon = Program.AppIconLarge();
            Font = SystemFonts.MessageBoxFont;
            BackColor = Color.White;
            ForeColor = Brand.Ink;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = Padding.Empty;

            // SyniQ branding (2026-12-13): the cobalt header band, the settings on white, the buttons on a canvas footer.
            var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = Padding.Empty };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f)); // the header and footer span the whole window
            root.Controls.Add(new BrandHeader("Cheque Printer", "Prints Syniq cheques on the office printer", "v" + Program.Version) { Dock = DockStyle.Fill });

            var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(16, 16, 16, 8) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            Span(grid, new Label
            {
                AutoSize = true,
                MaximumSize = new Size(700, 0),
                ForeColor = Brand.Ink2,
                Margin = new Padding(3, 0, 3, 12),
                Text = "Chrome (and every other program) gets a printer called \"" + Program.QueueName + "\". A cheque printed to it "
                     + "comes out on the printer below, placed where the cheque leaf goes through that printer.",
            });
            Row(grid, "Printer:", printerBox);
            Row(grid, "Paper tray:", binBox);
            Row(grid, "Printer address:", Flow(addressBox, Text_("IP of that printer, e.g. 192.168.110.236 - Syniq's Print cheque prints through it")));
            Row(grid, "Cheque leaf size:", Flow(leafW, Text_("x"), leafH, Text_("mm  (width x height, as you read the cheque)")));
            Row(grid, "Leaf goes in:", feedBox);
            Row(grid, "Paper size told to the printer:", mediaBox);
            Row(grid, "Leaf sits on that paper:", Flow(Text_("along the feed"), alongBox, Text_("across"), acrossBox));
            Span(grid, paperHint);
            Row(grid, "Move the print:", Flow(moveX, Text_("mm"), dirXBox, Text_("    "), moveY, Text_("mm"), dirYBox));
            Span(grid, new ToneLabel(Tone.Info)
            {
                MaximumSize = new Size(700, 0),
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(3, 12, 3, 0),
                Text = "First time on a printer: put plain paper cut to the cheque size (or a cancelled cheque) in the tray and press "
                     + "\"Print alignment test\". If the lines do not sit on the cheque's own lines, move the print by that many mm, "
                     + "test again, and Save.",
            });
            Span(grid, status);
            root.Controls.Add(grid);

            ButtonStyle.Primary(installButton);
            ButtonStyle.Secondary(testButton);
            ButtonStyle.Danger(uninstallButton);
            ButtonStyle.Secondary(closeButton);
            var buttons = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.LeftToRight, Margin = Padding.Empty, Padding = new Padding(14, 10, 14, 12), WrapContents = false, BackColor = Brand.Canvas, Dock = DockStyle.Fill };
            foreach (Button b in new[] { installButton, testButton, uninstallButton, closeButton }) b.Margin = new Padding(3, 0, 6, 0);
            buttons.Controls.AddRange(new Control[] { installButton, testButton, uninstallButton, closeButton });
            buttons.Paint += delegate(object sender, PaintEventArgs e) { using (var pen = new Pen(Brand.Line)) e.Graphics.DrawLine(pen, 0, 0, buttons.Width, 0); };
            root.Controls.Add(buttons);
            Controls.Add(root);

            FillFeed(true);
            alongBox.Items.Add(new Item<string>("front edge", "leading"));
            alongBox.Items.Add(new Item<string>("middle", "center"));
            alongBox.Items.Add(new Item<string>("back edge", "trailing"));
            acrossBox.Items.Add(new Item<string>("middle", "center"));
            acrossBox.Items.Add(new Item<string>("one side", "start"));
            acrossBox.Items.Add(new Item<string>("other side", "end"));
            dirXBox.Items.AddRange(new object[] { "right", "left" });
            dirYBox.Items.AddRange(new object[] { "down", "up" });

            printerBox.SelectedIndexChanged += delegate { if (!loading) PrinterChanged(); };
            feedBox.SelectedIndexChanged += delegate { if (!loading) FillMedia(null); };
            leafW.ValueChanged += delegate { if (!loading) { FillFeed(feedBox.SelectedIndex != 1); FillMedia(null); } };
            leafH.ValueChanged += delegate { if (!loading) { FillFeed(feedBox.SelectedIndex != 1); FillMedia(null); } };
            mediaBox.SelectedIndexChanged += delegate { if (!loading) UpdatePaperHint(); };
            acrossBox.SelectedIndexChanged += delegate { if (!loading) UpdatePaperHint(); };
            installButton.Click += delegate { Save(); };
            testButton.Click += delegate { PrintTest(); };
            uninstallButton.Click += delegate { Uninstall(); };
            closeButton.Click += delegate { Close(); };
            AcceptButton = installButton;
            CancelButton = closeButton;

            Load += delegate { LoadAll(); };
            ResumeLayout(false);
            PerformLayout();
        }

        static ComboBox DropDown(int width)
        {
            return new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width, Anchor = AnchorStyles.Left };
        }

        static NumericUpDown Number(int min, int max, int value)
        {
            return new NumericUpDown { Minimum = min, Maximum = max, Value = value, DecimalPlaces = 1, Increment = 0.5m, Width = 70, TextAlign = HorizontalAlignment.Right };
        }

        static Label Text_(string text)
        {
            return new Label { AutoSize = true, Text = text, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 3, 0) };
        }

        static FlowLayoutPanel Flow(params Control[] controls)
        {
            var f = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0) };
            f.Controls.AddRange(controls);
            return f;
        }

        static void Row(TableLayoutPanel grid, string label, Control control)
        {
            grid.Controls.Add(new Label { AutoSize = true, Text = label, Anchor = AnchorStyles.Left, ForeColor = Brand.Ink2, Margin = new Padding(3, 7, 14, 3) });
            control.Margin = new Padding(3, 3, 3, 3);
            grid.Controls.Add(control);
        }

        static void Span(TableLayoutPanel grid, Control control)
        {
            grid.Controls.Add(control);
            grid.SetColumnSpan(control, 2);
        }

        static string Mm(double v) { return v.ToString("0.#", CultureInfo.InvariantCulture); }

        /// <summary>A drop-down list as wide as its longest entry, so long printer names are not cut.</summary>
        static void FitDropDown(ComboBox box)
        {
            int w = box.Width;
            foreach (object o in box.Items)
                w = Math.Max(w, TextRenderer.MeasureText(o.ToString(), box.Font).Width + SystemInformation.VerticalScrollBarWidth + 8);
            box.DropDownWidth = w;
        }

        /// <summary>The feed choices, with the leaf's own sizes in them.</summary>
        void FillFeed(bool landscape)
        {
            bool was = loading;
            loading = true;
            try
            {
                feedBox.Items.Clear();
                feedBox.Items.Add(new Item<bool>("Short edge first (the " + Mm((double)leafH.Value) + " mm side goes in first) - usual", true));
                feedBox.Items.Add(new Item<bool>("Long edge first (the " + Mm((double)leafW.Value) + " mm side goes in first)", false));
                feedBox.SelectedIndex = landscape ? 0 : 1;
            }
            finally { loading = was; }
        }

        void LoadAll()
        {
            loading = true;
            string missingSaved = null, spoolerProblem = null;
            try
            {
                saved = Settings.Load();
                ownWrite = null; // the window shows the file as it is now
                Settings s = saved ?? new Settings();
                leafW.Value = Clamp(leafW, s.LeafWidthMm);
                leafH.Value = Clamp(leafH, s.LeafHeightMm);
                FillFeed(s.Landscape);
                SelectValue(alongBox, s.AlongAlign, 0);
                SelectValue(acrossBox, s.AcrossAlign, 0);
                moveX.Value = Clamp(moveX, Math.Abs(s.OffsetRightMm));
                dirXBox.SelectedIndex = s.OffsetRightMm < 0 ? 1 : 0;
                moveY.Value = Clamp(moveY, Math.Abs(s.OffsetDownMm));
                dirYBox.SelectedIndex = s.OffsetDownMm < 0 ? 1 : 0;
                addressBox.Text = s.PrinterAddress ?? "";

                string preferred = s.Printer;
                bool fromSaved = !string.IsNullOrEmpty(preferred);
                if (!fromSaved) preferred = UsersOwnDefaultPrinter();
                printerBox.Items.Clear();
                try
                {
                    foreach (string p in PrinterSettings.InstalledPrinters)
                    {
                        if (string.Equals(p, Program.QueueName, StringComparison.OrdinalIgnoreCase)) continue;
                        printerBox.Items.Add(p);
                    }
                }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    spoolerProblem = "Windows' print spooler is not answering (" + ex.Message + "). Start it, or restart the PC, and open this window again.";
                    fromSaved = false; // the saved printer is not "gone": the list could not be read
                }
                FitDropDown(printerBox);
                int idx = -1;
                for (int i = 0; i < printerBox.Items.Count; i++)
                {
                    if (string.Equals((string)printerBox.Items[i], preferred, StringComparison.OrdinalIgnoreCase)) idx = i;
                }
                if (idx < 0)
                {
                    // The saved printer is gone (renamed, or re-added as "... (Copy 1)"): never switch cheques to another printer unasked.
                    if (fromSaved) missingSaved = preferred;
                    else if (printerBox.Items.Count > 0) idx = 0;
                }
                printerBox.SelectedIndex = idx;
            }
            finally { loading = false; }
            PrinterChanged();
            if (spoolerProblem != null) printerProblem = spoolerProblem;
            else if (missingSaved != null)
                printerProblem = "The printer the cheques went to, \"" + missingSaved + "\", is not on this PC any more. Choose the printer for the cheques and press Save.";
            Settings first = Collect(true, saved);
            initialValues = first != null ? Canon(first) : null;
            testPrinted = false;
            // Remember the user's own default printer: the agent puts it back if Windows makes the cheque printer the default.
            try { UserState.SavePreviousDefault(Spooler.GetDefaultPrinter()); } catch (Exception) { }
            UpdateStatus(EnsureAgent());
        }

        static string UsersOwnDefaultPrinter()
        {
            try
            {
                string d = new PrinterSettings().PrinterName;
                if (!string.IsNullOrEmpty(d) && !string.Equals(d, Program.QueueName, StringComparison.OrdinalIgnoreCase)) return d;
            }
            catch (Exception) { }
            return UserState.LoadPreviousDefault() ?? "";
        }

        static decimal Clamp(NumericUpDown n, double v)
        {
            decimal d = Math.Round((decimal)v, 1, MidpointRounding.AwayFromZero);
            return d < n.Minimum ? n.Minimum : d > n.Maximum ? n.Maximum : d;
        }

        /// <summary>
        /// A box's value as it shows it: one decimal, rounded the way the box rounds (typed "0.25" shows "0.3", and
        /// must be saved as 0.3, not 0.25). Reading Value also takes in a number still being typed.
        /// </summary>
        static double AsShown(NumericUpDown n) { return (double)Math.Round(n.Value, 1, MidpointRounding.AwayFromZero); }

        static void SelectValue(ComboBox box, string value, int fallback)
        {
            for (int i = 0; i < box.Items.Count; i++)
            {
                var it = box.Items[i] as Item<string>;
                if (it != null && string.Equals(it.Value, value, StringComparison.OrdinalIgnoreCase)) { box.SelectedIndex = i; return; }
            }
            box.SelectedIndex = fallback;
        }

        bool SameAsSavedPrinter
        {
            get { return saved != null && string.Equals(saved.Printer, printerBox.SelectedItem as string, StringComparison.OrdinalIgnoreCase); }
        }

        void PrinterChanged()
        {
            caps = null;
            printerProblem = null;
            binBox.Items.Clear();
            mediaBox.Items.Clear();
            UpdatePaperHint();
            string printer = printerBox.SelectedItem as string;
            if (printer == null)
            {
                printerProblem = printerBox.Items.Count == 0 ? "No printer is installed on this PC. Install the printer first." : "Choose the printer the cheques should go to.";
                UpdateStatus(null);
                return;
            }
            Cursor = Cursors.WaitCursor;
            try { caps = PrinterCaps.Read(printer); }
            catch (Exception ex)
            {
                printerProblem = "Cannot read the printer \"" + printer + "\": " + ex.Message;
                UpdateStatus(null);
                return;
            }
            finally { Cursor = Cursors.Default; }

            BinChoice pick = null;
            if (SameAsSavedPrinter)
            {
                foreach (BinChoice b in caps.Bins) if (b.Feature == saved.BinFeature && b.Option == saved.BinOption) pick = b;
            }
            if (pick == null) pick = caps.SuggestBin();
            foreach (BinChoice b in caps.Bins) binBox.Items.Add(b);
            if (caps.Bins.Count == 0) binBox.Items.Add(new BinChoice { Feature = "", Option = "", Display = "(the printer's own choice)" });
            binBox.SelectedIndex = pick != null ? caps.Bins.IndexOf(pick) : 0;
            FitDropDown(binBox);

            FillMedia(SameAsSavedPrinter ? saved : null);
            UpdateStatus(null);
        }

        /// <summary>The paper sizes this printer can be told, the suggested one first (or the saved one kept selected).</summary>
        void FillMedia(Settings keep)
        {
            mediaBox.Items.Clear();
            if (caps == null) { UpdatePaperHint(); return; }
            bool landscape = feedBox.SelectedIndex != 1;
            double lw = (double)leafW.Value, lh = (double)leafH.Value;
            MediaChoice best = caps.SuggestMedia(lw, lh, landscape);
            var items = new List<Item<MediaChoice>>();
            if (best != null) items.Add(new Item<MediaChoice>(best.Display + "  (suggested)", best));
            double across = landscape ? lh : lw, along = landscape ? lw : lh;
            foreach (MediaChoice m in caps.Media)
            {
                if (best != null && m.Option == best.Option) continue;
                if (m.WidthMm > m.HeightMm || m.WidthMm + 0.5 < across || m.HeightMm + 0.5 < along) continue;
                items.Add(new Item<MediaChoice>(m.Display, m));
            }
            int sel = 0;
            if (keep != null && !string.IsNullOrEmpty(keep.MediaOption))
            {
                sel = -1;
                for (int i = 0; i < items.Count; i++)
                {
                    MediaChoice m = items[i].Value;
                    bool same = m.Option == keep.MediaOption && (!keep.IsCustomMedia
                        || (Math.Abs(m.WidthMm - keep.MediaWidthMm) < 0.05 && Math.Abs(m.HeightMm - keep.MediaHeightMm) < 0.05));
                    if (same) sel = i;
                }
                if (sel < 0)
                {
                    MediaChoice k = keep.IsCustomMedia ? PrinterCaps.CustomChoice(keep.MediaWidthMm, keep.MediaHeightMm)
                        : new MediaChoice { Option = keep.MediaOption, Display = keep.MediaDisplay, WidthMm = keep.MediaWidthMm, HeightMm = keep.MediaHeightMm };
                    items.Insert(0, new Item<MediaChoice>(k.Display + "  (saved)", k));
                    sel = 0;
                }
            }
            bool was = loading;
            loading = true;
            try
            {
                foreach (var it in items) mediaBox.Items.Add(it);
                if (mediaBox.Items.Count > 0) mediaBox.SelectedIndex = sel;
            }
            finally { loading = was; }
            FitDropDown(mediaBox);
            UpdatePaperHint();
        }

        /// <summary>A paper much wider than the leaf: the leaf is only in the middle if the tray centres the paper.</summary>
        void UpdatePaperHint()
        {
            var media = mediaBox.SelectedItem as Item<MediaChoice>;
            var across = acrossBox.SelectedItem as Item<string>;
            double leafAcross = feedBox.SelectedIndex != 1 ? (double)leafH.Value : (double)leafW.Value;
            double extra = media != null ? media.Value.WidthMm - leafAcross : 0;
            bool show = extra > 10 && across != null && across.Value == "center";
            paperHint.Text = show
                ? "That paper is " + Mm(extra) + " mm wider than the leaf. If this printer's tray holds paper against one side instead of in "
                  + "the middle, choose \"one side\" or \"other side\" above."
                : "";
            paperHint.Visible = show;
        }

        /// <summary>The window's values as settings; null (and, unless quiet, a message) when something is missing or wrong.</summary>
        Settings Collect(bool quiet) { return Collect(quiet, saved); }

        /// <summary>As Collect; the settings not shown in this window (e.g. MaxJobAgeMinutes) are kept from basis.</summary>
        Settings Collect(bool quiet, Settings basis)
        {
            // Reading the values first takes in a number still being typed (Enter right after typing) - and for a new
            // leaf size refills the paper sizes - before anything else is read.
            double lw = AsShown(leafW), lh = AsShown(leafH), mx = AsShown(moveX), my = AsShown(moveY);
            string printer = printerBox.SelectedItem as string;
            if (string.IsNullOrEmpty(printer)) { if (!quiet) Say("Choose the printer the cheques should go to."); return null; }
            var media = mediaBox.SelectedItem as Item<MediaChoice>;
            if (media == null) { if (!quiet) Say("Choose the paper size to tell the printer."); return null; }
            Settings s = basis != null ? basis.Clone() : new Settings();
            s.Printer = printer;
            var bin = binBox.SelectedItem as BinChoice;
            s.BinFeature = bin != null ? bin.Feature : "";
            s.BinOption = bin != null ? bin.Option : "";
            s.BinDisplay = bin != null && !string.IsNullOrEmpty(bin.Option) ? bin.Display : "";
            s.LeafWidthMm = lw;
            s.LeafHeightMm = lh;
            s.Landscape = feedBox.SelectedIndex != 1;
            s.MediaOption = media.Value.Option;
            s.MediaDisplay = media.Value.Display;
            s.MediaWidthMm = media.Value.WidthMm;
            s.MediaHeightMm = media.Value.HeightMm;
            s.AlongAlign = ((Item<string>)alongBox.SelectedItem).Value;
            s.AcrossAlign = ((Item<string>)acrossBox.SelectedItem).Value;
            s.OffsetRightMm = mx * (dirXBox.SelectedIndex == 1 ? -1 : 1);
            s.OffsetDownMm = my * (dirYBox.SelectedIndex == 1 ? -1 : 1);
            s.PrinterAddress = addressBox.Text.Trim();
            double across = s.Landscape ? lh : lw, along = s.Landscape ? lw : lh;
            if (s.MediaWidthMm + 0.5 < across || s.MediaHeightMm + 0.5 < along)
            {
                if (!quiet) Say("The paper size \"" + s.MediaDisplay + "\" is smaller than the " + Mm(lw) + " x " + Mm(lh) + " mm cheque leaf. Choose a bigger paper size.");
                return null;
            }
            return s;
        }

        bool Unsaved(Settings s) { return saved == null || Canon(s) != Canon(saved); }

        static bool Same(Settings a, Settings b)
        {
            if (a == null || b == null) return a == null && b == null;
            return Canon(a) == Canon(b);
        }

        /// <summary>Settings as they read back from settings.ini (values are trimmed there), so equal ones compare equal.</summary>
        static string Canon(Settings s) { return Settings.Parse(s.Serialize()).Serialize(); }

        /// <summary>Canon text, "" for no settings (as ownWrite keeps it).</summary>
        static string TextOf(Settings s) { return s != null ? Canon(s) : ""; }

        /// <summary>settings.ini as it is now, as TextOf.</summary>
        static string FileText() { return TextOf(Settings.Load()); }

        /// <summary>
        /// Whether closing should ask first. Installed: values differ from the saved ones. Before the first Install:
        /// values changed since the window opened, or an alignment test was printed (tuning is easily left unsaved).
        /// </summary>
        bool HasChanges()
        {
            Settings now = Collect(true);
            if (saved == null) return testPrinted || (now != null && Canon(now) != initialValues);
            return now != null && Unsaved(now);
        }

        /// <summary>For the diagnostics: whether closing now would ask.</summary>
        internal bool WouldAskToSave { get { return HasChanges(); } }

        /// <summary>
        /// Install, save, or repair. True when all of it went through; false also when the settings were stored but a
        /// later part of setup failed (the window then stays open to try again).
        /// </summary>
        bool Save()
        {
            string older = OlderCopyProblem();
            if (older != null)
            {
                UpdateStatus(older);
                MessageBox.Show(this, older + "\n\nSaving here would put this older copy back in place of the newer one. "
                    + "To go back to this copy on purpose: Uninstall, then Install.", Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            Settings s = Collect(false);
            if (s == null) return false;
            // Saved somewhere else since this window opened (a window in another Windows account, or a setup step that
            // stopped half-way)? Never overwrite that unasked, and judge what changes against the file as it is now.
            Settings current = Settings.Load();
            if (!Same(current, saved) && !Same(current, s) && TextOf(current) != ownWrite)
            {
                DialogResult answer = MessageBox.Show(this, current == null
                    ? "The cheque printer was removed (in another Windows account, or another window) after this window was opened.\n\n"
                        + "Yes: set it up again with the values in this window.\nNo: start again from the usual values."
                    : "The cheque printer settings were changed somewhere else (in another Windows account, or another window) after this window was opened.\n\n"
                        + "Yes: save the values in this window over them.\nNo: show the newer settings in this window instead (the changes made here are dropped).",
                    Program.AppName, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
                if (answer == DialogResult.Cancel) return false;
                if (answer == DialogResult.No)
                {
                    LoadAll();
                    return false;
                }
                s = Collect(true, current) ?? s;
            }
            string refused = CheckWithPrinter(s);
            if (refused != null)
            {
                UpdateStatus("Not saved: " + refused);
                MessageBox.Show(this, refused, Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            bool wasInstalled = Program.IsInstalled;
            bool leafChanged = current == null || Math.Abs(current.LeafWidthMm - s.LeafWidthMm) > 0.01 || Math.Abs(current.LeafHeightMm - s.LeafHeightMm) > 0.01;
            bool sameProgram = Program.RunningInstalledCopy || Installer.SameFiles(Program.SelfPath, Program.InstalledExe);
            // The paper size Chrome prints on must be this leaf's size, whatever the file said before.
            bool machine = !wasInstalled || leafChanged || !sameProgram || !Installer.FormMatches(s) || Installer.MachineProblem() != null;

            string agentProblem;
            Cursor = Cursors.WaitCursor;
            try
            {
                if (!machine)
                {
                    try { s.Save(); }
                    catch (UnauthorizedAccessException) { machine = true; }
                    catch (IOException) { machine = true; }
                }
                if (machine)
                {
                    string result = Program.RunMachineStep("/install-machine", s.ToBase64());
                    if (result == null) { UpdateStatus("Nothing was changed: Windows' permission question was answered No."); return false; }
                    if (result != "OK")
                    {
                        EnsureAgent(); // the step may have stopped it before it failed
                        if (Same(Settings.Load(), s))
                        {
                            // Stored before a later part (the program update, the start at sign-in) failed: these values
                            // are the settings now, so this window must not call them unsaved.
                            saved = s;
                            ownWrite = null;
                            string again = "Press \"" + (Program.IsInstalled ? "Save" : "Install") + "\" to try again.";
                            UpdateStatus("The settings were saved, but setup did not finish: " + result + " " + again);
                            MessageBox.Show(this, "The settings were saved, but setup did not finish:\n\n" + result + "\n\n" + again,
                                Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                            return false;
                        }
                        UpdateStatus("Setup did not finish: " + result);
                        MessageBox.Show(this, "Setup did not finish:\n\n" + result, Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return false;
                    }
                }
                saved = s;
                ownWrite = null;
                agentProblem = EnsureAgent();
            }
            finally
            {
                Cursor = Cursors.Default;
                // What this window's own step wrote (it writes nothing but s) is not a change made "somewhere else". Other
                // content that appeared meanwhile is another account's, and is still asked about.
                if (FileText() == TextOf(s)) ownWrite = TextOf(s);
            }

            UpdateStatus(agentProblem);
            if (!wasInstalled)
            {
                MessageBox.Show(this,
                    "Installed.\n\nIn Chrome, print the cheque to the printer \"" + Program.QueueName + "\". It goes to " + s.Printer
                    + (string.IsNullOrEmpty(s.BinDisplay) ? "" : " (" + s.BinDisplay + ")") + ".\n\n"
                    + "Before the first real cheque, press \"Print alignment test\" with plain paper cut to the cheque size."
                    + (agentProblem != null ? "\n\n" + agentProblem : ""),
                    Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            return true;
        }

        /// <summary>Makes sure the background part runs for this Windows user: null when it does, else what to tell the user.</summary>
        static string EnsureAgent()
        {
            try
            {
                if (!Program.IsInstalled || Program.AgentRunning()) return null;
                if (!Program.RunningAsSessionUser())
                    return "Set up from another Windows account: it starts for the signed-in user when they open \"" + Program.AppName
                        + "\" from the Start menu (or sign in to Windows again).";
                return Program.StartAgent() ? null : "The background part did not start. Sign out of Windows and in again.";
            }
            catch (Exception ex) { return "The background part did not start: " + ex.Message; }
        }

        /// <summary>Asks the printer's driver to take these settings; null if it keeps them, else what it would change.</summary>
        string CheckWithPrinter(Settings s)
        {
            Cursor = Cursors.WaitCursor;
            try
            {
                PrinterCaps c = caps ?? PrinterCaps.Read(s.Printer);
                using (System.Printing.PrintQueue q = Queues.Open(s.Printer))
                {
                    string fix;
                    string changed = Tickets.Check(Tickets.Validated(q, c, s), c, s, out fix);
                    return changed == null ? null : "The printer \"" + s.Printer + "\" would not print the cheque as set: " + changed + ". " + fix;
                }
            }
            catch (Exception ex) { return "The printer \"" + s.Printer + "\" could not be checked: " + ex.Message; }
            finally { Cursor = Cursors.Default; }
        }

        /// <summary>Prints the test with the values in the window (saved or not), to try an adjustment before saving it.</summary>
        void PrintTest()
        {
            Settings s = Collect(false);
            if (s == null) return;
            if (!string.IsNullOrEmpty(s.PrinterAddress))
            {
                PrintTestDirect(s);
                return;
            }
            if (MessageBox.Show(this, ChequeJob.LoadingPrompt(s), Program.AppName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            Cursor = Cursors.WaitCursor;
            try
            {
                string summary = ChequeJob.Print(TestPattern.Build(s), s, "Syniq cheque alignment test");
                testPrinted = true;
                Log.Write("alignment test from settings: " + summary);
                UpdateStatus("Alignment test sent to " + s.Printer + ". Compare it with a cheque leaf and move the print if needed, then test again."
                    + (Unsaved(s) ? " These values are NOT saved yet: press " + installButton.Text + " to keep them." : ""));
            }
            catch (Exception ex)
            {
                UpdateStatus("The alignment test was not printed: " + ex.Message);
            }
            finally { Cursor = Cursors.Default; }
        }

        /// <summary>
        /// The alignment test the way Syniq's Print cheque prints (2026-12-13): an A4 page laid out for this printer
        /// (PdfSheet), straight to the printer's address over IPP - so the test lands exactly where a cheque will.
        /// </summary>
        void PrintTestDirect(Settings s)
        {
            string edge = s.Landscape ? "short edge first, its right-hand end (the date / signature end) going in first" : "long edge first";
            if (MessageBox.Show(this, "Put plain paper cut to the cheque size (" + Mm(s.LeafWidthMm) + " x " + Mm(s.LeafHeightMm) + " mm), or a cancelled cheque, in "
                    + (string.IsNullOrEmpty(s.BinDisplay) ? s.Printer : s.Printer + ", " + s.BinDisplay) + ", face up, " + edge + ", between the guides.\n\nPrint the alignment test now?",
                    Program.AppName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            Cursor = Cursors.WaitCursor;
            try
            {
                Ipp.Answer a = Ipp.PrintPdf(s.PrinterAddress, PdfSheet.AlignmentTest(s), "Syniq cheque alignment test", Environment.UserName);
                if (!a.Ok)
                {
                    UpdateStatus("The printer at " + s.PrinterAddress + " refused the alignment test (" + (a.Message ?? "IPP status 0x" + a.Status.ToString("x4")) + ").");
                    return;
                }
                testPrinted = true;
                Log.Write("alignment test (direct) to " + s.PrinterAddress + (a.JobId.HasValue ? ", job " + a.JobId.Value : ""));
                UpdateStatus("Alignment test sent to " + s.PrinterAddress + ". Compare it with a cheque leaf and move the print if needed, then test again."
                    + (Unsaved(s) ? " These values are NOT saved yet: press " + installButton.Text + " to keep them." : ""));
            }
            catch (Exception ex)
            {
                UpdateStatus("The printer at " + s.PrinterAddress + " could not be reached (" + ex.Message + "). Check the address, and that the printer is on and on this network.");
            }
            finally { Cursor = Cursors.Default; }
        }

        void Uninstall()
        {
            if (MessageBox.Show(this, "Remove the Syniq Cheque Printer from this PC?\n\nThe printer \"" + Program.QueueName + "\" disappears from Chrome.",
                    Program.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Cursor = Cursors.WaitCursor;
            string result;
            string fileBefore = FileText();
            try { result = Program.RunMachineStep("/uninstall-machine"); }
            finally { Cursor = Cursors.Default; }
            if (result == null) return;
            if (fileBefore != "" && FileText() == "") ownWrite = ""; // removed by this window, even if another part was not
            if (result == "OK")
            {
                MessageBox.Show(this, "The Syniq Cheque Printer has been removed.", Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                closeWithoutAsking = true;
                Close();
                return;
            }
            MessageBox.Show(this, Installer.NotRemovedText(result), Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            UpdateStatus(null);
        }

        /// <summary>Changed values are not thrown away without asking (a perfect alignment test is easily left unsaved).</summary>
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel || closeWithoutAsking || e.CloseReason != CloseReason.UserClosing || !HasChanges()) return;
            string question = saved == null
                ? "Install the Syniq Cheque Printer with these settings before closing?\n\n(Otherwise the printer and the adjustments chosen here are not kept.)"
                : "Save the changes before closing?";
            DialogResult r = MessageBox.Show(this, question, Program.AppName, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel || (r == DialogResult.Yes && !Save())) e.Cancel = true;
        }

        void Say(string text) { MessageBox.Show(this, text, Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information); }

        /// <summary>
        /// When this copy is older than the one installed on this PC (a download kept from before an update): saving
        /// from it would put the older program, without the newer one's fixes, back in place. Null otherwise.
        /// </summary>
        static string OlderCopyProblem()
        {
            if (!Program.IsInstalled || Program.RunningInstalledCopy || Installer.SameFiles(Program.SelfPath, Program.InstalledExe)) return null;
            if (Program.CompareWithInstalled() >= 0) return null;
            // "Close this window" first: while it is open, the Start menu entry only brings this window back (one per user).
            return "This copy of the program is older than the one installed on this PC. Close this window, then open \"" + Program.AppName + "\" from the Start menu.";
        }

        /// <summary>Where the install stands, and how the status line shows it (green only when nothing is left to do).</summary>
        static string StateText(out Tone tone)
        {
            tone = Tone.Info;
            if (!Program.IsInstalled) return "Not installed yet: choose the printer and tray, then press Install (Windows asks for permission).";
            tone = Tone.Warning;
            string older = OlderCopyProblem();
            if (older != null) return older;
            string repair = Installer.MachineProblem();
            if (repair != null) return "Needs repair: " + repair + " Press Save to repair it (Windows asks for permission).";
            tone = Tone.Info;
            if (!Program.RunningInstalledCopy && !Installer.SameFiles(Program.SelfPath, Program.InstalledExe))
                return Program.CompareWithInstalled() > 0
                    ? "Installed with an older copy of this program. Press Save to update it to this copy (Windows asks for permission)."
                    : "Installed from another copy of this program. Press Save to put this copy in its place (Windows asks for permission).";
            if (!Program.AgentRunning())
                return Program.RunningAsSessionUser()
                    ? "Installed, but not running for you right now: press Save to start it."
                    : "Installed. It starts for the signed-in user when they open \"" + Program.AppName + "\" from the Start menu.";
            tone = Tone.Positive;
            Settings now = Settings.Load();
            if (now != null && !string.IsNullOrEmpty(now.PrinterAddress))
                return "Installed and running. Syniq's Print cheque prints straight to " + now.PrinterAddress + " through this PC.";
            return "Installed and running. In Chrome, print cheques to \"" + Program.QueueName + "\" - or enter the printer address above so Syniq's Print cheque prints in one click.";
        }

        void UpdateStatus(string message)
        {
            bool installed = Program.IsInstalled;
            installButton.Text = installed ? "Save" : "Install";
            uninstallButton.Visible = installed || Installer.AnyPartPresent();
            testButton.Enabled = caps != null;
            // Amber for a problem, cobalt for "here is the next step" or something under way, green when nothing is left to do.
            Tone tone;
            if (message != null) { status.Text = message; tone = IsProgress(message) ? Tone.Info : Tone.Warning; }
            else if (printerProblem != null) { status.Text = printerProblem; tone = Tone.Warning; }
            else status.Text = StateText(out tone);
            status.SetTone(tone);
        }

        /// <summary>A status message that reports something done or under way, not a problem (e.g. "Alignment test sent ...").</summary>
        static bool IsProgress(string message)
        {
            return message != null && (message.StartsWith("Alignment test sent", StringComparison.Ordinal) || message.StartsWith("Installed", StringComparison.Ordinal));
        }
    }
}
