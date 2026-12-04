using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;
using PackingLibrary;

namespace PackedColumn
{
    internal sealed class EditField
    {
        public string Name, Description;
        public double Min, Max, Value;
    }

    internal sealed class ColumnEditForm : Form
    {
        private const int LabelMaxWidth = 260;
        private static readonly Padding LabelMargin = new Padding(3, 6, 3, 6);

        // ---- state ----
        private readonly List<EditField> _fields;
        private readonly Dictionary<EditField, TextBox> _boxes = new Dictionary<EditField, TextBox>();
        private readonly ErrorProvider _err = new ErrorProvider { BlinkStyle = ErrorBlinkStyle.NeverBlink };

        private PackingManager _manager;
        private string _loadedLibraryPath;
        private bool _predictiveWanted;   // the user's choice, kept even while the box is greyed out
        private bool _loading;            // suppresses combo-box events during programmatic updates

        // ---- controls ----
        private TabControl _tabs;
        private TabPage _pageParams, _pagePacking;
        private TextBox _libraryPathBox, _sourceBox;
        private ComboBox _soluteBox;
        private ComboBox _familyBox, _typeBox;
        private CheckBox _predictiveBox;
        private DataGridView _infoGrid;

        // ---- results ----
        public IList<EditField> Fields { get { return _fields; } }
        public PackingManager Manager { get { return _manager; } }
        public Packing SelectedPacking { get; private set; }   // null if none selected
        public bool PredictiveModelling { get; private set; }
        public string LibraryPath { get; private set; }
        public string SoluteName { get; private set; }

        public ColumnEditForm(
            string title,
            List<EditField> fields,
            string report,
            PackingManager manager,
            string family,
            string packingName,
            bool predictiveModelling,
            string libraryPath,
            string soluteName,
            string[] availableSolutes)
        {
            _fields = fields;
            _manager = manager;
            _predictiveWanted = predictiveModelling;
            _loadedLibraryPath = TryGetFullPath(libraryPath);   // null lets the user correct the path

            Text = title;
            ClientSize = new Size(580, 460);
            MinimumSize = new Size(500, 420);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowIcon = false;
            TopMost = true;   // the PME gives us no parent window, so avoid hiding behind it

            _tabs = new TabControl { Dock = DockStyle.Fill };
            _pageParams = BuildParametersPage(libraryPath, soluteName, availableSolutes);
            _pagePacking = BuildPackingPage();
            _tabs.TabPages.Add(_pageParams);
            _tabs.TabPages.Add(_pagePacking);
            _tabs.TabPages.Add(BuildResultsPage(report));

            var buttons = BuildButtonPanel();

            // Added last so it docks first and the tabs fill what remains.
            Controls.Add(_tabs);
            Controls.Add(buttons);

            PopulateFamilies(family, packingName);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _err.Dispose();
            base.Dispose(disposing);
        }

        // =====================================================================
        //  UI construction
        // =====================================================================

        private TabPage BuildParametersPage(string libraryPath, string soluteName, string[] availableSolutes)
        {
            var grid = NewFormGrid(50, 50);
            grid.AutoScroll = true;

            foreach (var f in _fields)
            {
                var tb = new TextBox { Text = f.Value.ToString("G6", CultureInfo.CurrentCulture) };
                _boxes[f] = tb;
                AddRow(grid, f.Description, tb);
            }

            _libraryPathBox = new TextBox { Text = libraryPath ?? "" };
            AddRow(grid, "Packing library JSON file", BuildLibraryPicker());

            _soluteBox = BuildSoluteBox(soluteName, availableSolutes);
            AddRow(grid, "Solute component name", _soluteBox);

            // Filler row: soaks up the leftover height so the AutoSize rows above stay compact.
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            grid.RowCount = grid.RowStyles.Count;

            var page = NewTabPage("Parameters");
            page.Controls.Add(grid);
            return page;
        }

        // Dropdown of the components found on the inlet streams. If none are known
        // (ports not connected yet) it stays editable so a name can still be typed.
        private static ComboBox BuildSoluteBox(string current, string[] available)
        {
            bool haveList = available != null && available.Length > 0;

            var box = new ComboBox
            {
                DropDownStyle = haveList ? ComboBoxStyle.DropDownList : ComboBoxStyle.DropDown
            };

            if (haveList)
            {
                box.Items.AddRange(available);

                // exact match, because the unit looks the solute up with Array.IndexOf
                int idx = Array.IndexOf(available, (current ?? "").Trim());
                box.SelectedIndex = idx;   // -1 if the saved name is not available -> user must choose
            }
            else
            {
                box.Text = current ?? "";
            }
            return box;
        }

        // Text box + Browse + Reload on one row.
        private Control BuildLibraryPicker()
        {
            var panel = new TableLayoutPanel
            {
                ColumnCount = 3,
                RowCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = Padding.Empty
            };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _libraryPathBox.Anchor = AnchorStyles.Left | AnchorStyles.Right;

            var browse = NewSmallButton("Browse...");
            browse.Click += (s, e) => BrowseForLibrary();

            var reload = NewSmallButton("Reload");
            reload.Click += (s, e) => ReloadLibrary(_libraryPathBox.Text, true);

            panel.Controls.Add(_libraryPathBox, 0, 0);
            panel.Controls.Add(browse, 1, 0);
            panel.Controls.Add(reload, 2, 0);
            return panel;
        }

        private TabPage BuildPackingPage()
        {
            var layout = NewFormGrid(30, 70);
            layout.ColumnStyles[0] = new ColumnStyle(SizeType.Percent, 25);
            layout.ColumnStyles[1] = new ColumnStyle(SizeType.Percent, 75);

            _familyBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            _typeBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FormattingEnabled = true };
            _predictiveBox = new CheckBox
            {
                Text = "Predictive modelling",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = LabelMargin
            };

            // show the packing's name rather than the object's type name
            _typeBox.Format += (s, e) =>
            {
                var p = e.ListItem as Packing;
                if (p != null) e.Value = p.Identity.Name;
            };

            _familyBox.SelectedIndexChanged += (s, e) => { if (!_loading) FillTypes(null); };
            _typeBox.SelectedIndexChanged += (s, e) => { if (!_loading) ShowPackingInfo(); };
            _predictiveBox.CheckedChanged += (s, e) =>
            {
                if (_predictiveBox.Enabled) _predictiveWanted = _predictiveBox.Checked;
            };

            _infoGrid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                MultiSelect = false,
                BackgroundColor = SystemColors.Window,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect
            };
            _infoGrid.Columns.Add("prop", "Property");
            _infoGrid.Columns.Add("val", "Value");
            _infoGrid.Columns[0].FillWeight = 45;
            _infoGrid.Columns[1].FillWeight = 55;

            AddRow(layout, "Packing family", _familyBox);
            AddRow(layout, "Packing type", _typeBox);

            // checkbox row, spanning both columns
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(_predictiveBox, 0, layout.RowStyles.Count - 1);
            layout.SetColumnSpan(_predictiveBox, 2);

            // properties grid takes all remaining space
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(_infoGrid, 0, layout.RowStyles.Count - 1);
            layout.SetColumnSpan(_infoGrid, 2);

            // Billet-Schultes source (read-only), fixed height at the bottom
            _sourceBox = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                WordWrap = true,
                ScrollBars = ScrollBars.Vertical,
                Height = 60
            };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            int sourceRow = layout.RowStyles.Count - 1;
            layout.Controls.Add(new Label
            {
                Text = "Billet-Schultes source",
                AutoSize = true,
                Anchor = AnchorStyles.Left | AnchorStyles.Top,
                Margin = LabelMargin
            }, 0, sourceRow);
            _sourceBox.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            layout.Controls.Add(_sourceBox, 1, sourceRow);

            var page = NewTabPage("Packing");
            page.Controls.Add(layout);
            return page;
        }

        private static TabPage BuildResultsPage(string report)
        {
            var page = NewTabPage("Results");
            page.Controls.Add(new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                Dock = DockStyle.Fill,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Font = new Font(FontFamily.GenericMonospace, 9f),
                Text = (report ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n")
            });
            return page;
        }

        private FlowLayoutPanel BuildButtonPanel()
        {
            var panel = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(8)
            };

            var cancel = new Button { Text = "Cancel", Size = new Size(80, 28), DialogResult = DialogResult.Cancel };
            var ok = new Button { Text = "OK", Size = new Size(80, 28) };
            ok.Click += OnOk;

            // right-to-left flow: first added ends up on the far right
            panel.Controls.Add(cancel);
            panel.Controls.Add(ok);

            AcceptButton = ok;
            CancelButton = cancel;
            return panel;
        }

        // ---- layout helpers ----

        private static TabPage NewTabPage(string text)
        {
            return new TabPage(text) { Padding = new Padding(8), UseVisualStyleBackColor = true };
        }

        private static TableLayoutPanel NewFormGrid(float col0Percent, float col1Percent)
        {
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, col0Percent));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, col1Percent));
            return grid;
        }

        private static Button NewSmallButton(string text)
        {
            return new Button
            {
                Text = text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(75, 25),
                Anchor = AnchorStyles.Left,
                Margin = new Padding(3, 0, 0, 0)
            };
        }

        // Adds "label | control" as the next row of a two-column grid.
        private static void AddRow(TableLayoutPanel grid, string label, Control control)
        {
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(new Label
            {
                Text = label,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                MaximumSize = new Size(LabelMaxWidth, 0),
                Margin = LabelMargin
            });
            control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            grid.Controls.Add(control);
        }

        // =====================================================================
        //  Packing family / type handling
        // =====================================================================

        private void PopulateFamilies(string preferredFamily, string preferredPacking)
        {
            if (_manager == null) { ShowPackingInfo(); return; }

            _loading = true;
            try
            {
                _familyBox.BeginUpdate();
                try
                {
                    _familyBox.Items.Clear();
                    foreach (string fam in _manager.GetFamilies())
                        _familyBox.Items.Add(fam);
                }
                finally { _familyBox.EndUpdate(); }

                int idx = string.IsNullOrEmpty(preferredFamily) ? -1 : _familyBox.FindStringExact(preferredFamily);
                if (idx < 0 && _familyBox.Items.Count > 0) idx = 0;
                _familyBox.SelectedIndex = idx;
            }
            finally { _loading = false; }

            FillTypes(preferredPacking);
        }

        private void FillTypes(string preferredName)
        {
            _loading = true;
            try
            {
                _typeBox.Items.Clear();

                string fam = _familyBox.SelectedItem as string;
                if (fam != null && _manager != null)
                {
                    var packings = _manager.GetPackingsByFamily(fam);
                    int idx = 0;

                    for (int i = 0; i < packings.Count; i++)
                    {
                        _typeBox.Items.Add(packings[i]);
                        if (preferredName != null &&
                            string.Equals(packings[i].Identity.Name, preferredName, StringComparison.OrdinalIgnoreCase))
                            idx = i;
                    }

                    if (_typeBox.Items.Count > 0) _typeBox.SelectedIndex = idx;
                }
            }
            finally { _loading = false; }

            ShowPackingInfo();
        }

        private void ShowPackingInfo()
        {
            _infoGrid.Rows.Clear();
            var p = _typeBox.SelectedItem as Packing;

            // Set Enabled first so the CheckedChanged handler ignores the next line when greyed out.
            bool available = p?.PredictiveModel?.Available == true;
            _predictiveBox.Enabled = available;
            _predictiveBox.Checked = available && _predictiveWanted;

            _sourceBox.Text = (p?.BilletSchultes?.Source ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n");

            if (p == null) return;

            var rows = new List<KeyValuePair<string, string>>();
            Flatten(p, "", rows, 0);
            foreach (var r in rows) _infoGrid.Rows.Add(r.Key, r.Value);
        }

        // Lists simple properties, descending into nested objects (e.g. Identity) up to 2 levels.
        private static void Flatten(object obj, string prefix, List<KeyValuePair<string, string>> rows, int depth)
        {
            foreach (var prop in obj.GetType().GetProperties())
            {
                if (prop.GetIndexParameters().Length > 0) continue;

                object value;
                try { value = prop.GetValue(obj, null); }
                catch { continue; }

                string name = prefix + prop.Name;

                // unwrap double? -> double, int? -> int, etc.
                Type t = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;

                if (value == null)
                {
                    rows.Add(new KeyValuePair<string, string>(name, "n/a"));
                }
                else if (IsLeaf(t))
                {
                    string text = value is IFormattable f
                        ? f.ToString(null, CultureInfo.InvariantCulture)
                        : Convert.ToString(value, CultureInfo.InvariantCulture);
                    rows.Add(new KeyValuePair<string, string>(name, text));
                }
                else if (value is IEnumerable)
                {
                    // skip collections
                }
                else if (depth < 2)
                {
                    Flatten(value, name + ".", rows, depth + 1);
                }
            }
        }

        private static bool IsLeaf(Type t)
        {
            return t.IsPrimitive || t.IsEnum
                || t == typeof(string) || t == typeof(decimal)
                || t == typeof(DateTime) || t == typeof(Guid);
        }

        // =====================================================================
        //  Library loading
        // =====================================================================

        private void BrowseForLibrary()
        {
            using (var dialog = new OpenFileDialog
            {
                Title = "Select packing library",
                Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false
            })
            {
                string dir = TryGetDirectory(_libraryPathBox.Text);
                if (dir != null) dialog.InitialDirectory = dir;

                if (dialog.ShowDialog(this) != DialogResult.OK) return;

                _libraryPathBox.Text = dialog.FileName;
                ReloadLibrary(dialog.FileName, true);
            }
        }

        // Returns true if the library at 'path' is now loaded.
        private bool ReloadLibrary(string path, bool showSuccessMessage)
        {
            path = (path ?? "").Trim();

            if (path.Length == 0)
            {
                ShowMessage("Please specify a packing library path.", MessageBoxIcon.Warning);
                return false;
            }

            if (!File.Exists(path))
            {
                ShowMessage("The specified library file does not exist.", MessageBoxIcon.Warning);
                return false;
            }

            try
            {
                // Remember current selection
                string oldFamily = _familyBox.SelectedItem as string;
                string oldPacking = (_typeBox.SelectedItem as Packing)?.Identity.Name;

                // Replace the manager only after successful loading
                _manager = PackingManager.Load(path);
                _loadedLibraryPath = Path.GetFullPath(path);

                PopulateFamilies(oldFamily, oldPacking);

                if (showSuccessMessage)
                    ShowMessage("Packing library successfully loaded.\n\nFamilies: " + _familyBox.Items.Count,
                                MessageBoxIcon.Information);
                return true;
            }
            catch (Exception ex)
            {
                ShowMessage("Could not load packing library:\n\n" + ex.Message, MessageBoxIcon.Error);
                return false;
            }
        }

        private void ShowMessage(string text, MessageBoxIcon icon)
        {
            MessageBox.Show(this, text, "Packing library", MessageBoxButtons.OK, icon);
        }

        private static string TryGetFullPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try { return Path.GetFullPath(path.Trim()); }
            catch (Exception) { return null; }
        }

        private static string TryGetDirectory(string path)
        {
            try
            {
                string dir = Path.GetDirectoryName((path ?? "").Trim());
                return !string.IsNullOrEmpty(dir) && Directory.Exists(dir) ? dir : null;
            }
            catch (Exception) { return null; }   // invalid characters, empty string, too long...
        }

        // =====================================================================
        //  Validation / OK
        // =====================================================================

        private void OnOk(object sender, EventArgs e)
        {
            Dictionary<EditField, double> parsed;
            bool paramsOk = TryParseFields(out parsed);
            paramsOk &= ValidateLibraryPath();
            paramsOk &= ValidateSolute();
            bool packingOk = ValidatePackingSelected();

            // bring the first tab containing an error to the front
            if (!paramsOk) { _tabs.SelectedTab = _pageParams; return; }
            if (!packingOk) { _tabs.SelectedTab = _pagePacking; return; }

            foreach (var kv in parsed)
                kv.Key.Value = kv.Value;

            LibraryPath = _libraryPathBox.Text.Trim();
            SoluteName = _soluteBox.Text.Trim();
            SelectedPacking = _typeBox.SelectedItem as Packing;
            PredictiveModelling = _predictiveBox.Enabled && _predictiveBox.Checked;

            DialogResult = DialogResult.OK;
            Close();
        }

        private bool TryParseFields(out Dictionary<EditField, double> parsed)
        {
            parsed = new Dictionary<EditField, double>();
            bool allValid = true;

            foreach (var f in _fields)
            {
                TextBox tb = _boxes[f];
                double v;
                string msg = null;

                if (!TryParseNumber(tb.Text, out v))
                    msg = "Not a valid number.";
                else if (v < f.Min || v > f.Max)
                    msg = string.Format(CultureInfo.CurrentCulture,
                          "Value must be between {0:G6} and {1:G6}.", f.Min, f.Max);

                _err.SetError(tb, msg ?? "");
                if (msg == null) parsed[f] = v; else allValid = false;
            }
            return allValid;
        }

        private static bool TryParseNumber(string text, out double value)
        {
            bool ok = double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
                   || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
            return ok && !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private bool ValidateLibraryPath()
        {
            string path = _libraryPathBox.Text.Trim();
            string error = null;

            if (path.Length == 0)
            {
                error = "Please specify a packing library path.";
            }
            else
            {
                string fullPath = TryGetFullPath(path);
                if (fullPath == null)
                    error = "Invalid library path.";
                else if (!string.Equals(fullPath, _loadedLibraryPath, StringComparison.OrdinalIgnoreCase)
                         && !ReloadLibrary(path, false))
                    error = "The packing library could not be loaded.";
            }

            _err.SetError(_libraryPathBox, error ?? "");
            return error == null;
        }

        private bool ValidateSolute()
        {
            bool ok = _soluteBox.Text.Trim().Length > 0;
            _err.SetError(_soluteBox, ok ? "" : "Please select a solute component.");
            return ok;
        }

        private bool ValidatePackingSelected()
        {
            bool ok = _typeBox.SelectedItem != null;
            _err.SetError(_typeBox, ok ? "" : "Please select a packing type.");
            return ok;
        }
    }
}