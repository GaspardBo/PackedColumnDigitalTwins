using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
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
        private readonly List<EditField> _fields;
        private readonly Dictionary<EditField, TextBox> _boxes = new Dictionary<EditField, TextBox>();
        private readonly ErrorProvider _err = new ErrorProvider();

        public IList<EditField> Fields { get { return _fields; } }

        private PackingManager _manager;
        private string _loadedLibraryPath;
        private ComboBox _familyBox, _typeBox;
        private CheckBox _predictiveBox;
        private bool _predictiveWanted;   // the user's choice, kept even while the box is greyed out
        public bool PredictiveModelling { get; private set; }

        private TextBox _libraryPathBox;
        private TextBox _soluteNameBox;

        public string LibraryPath { get; private set; }
        public string SoluteName { get; private set; }

        public PackingManager Manager { get { return _manager; } }

        private DataGridView _infoGrid;

        // The packing chosen by the user (null if none selected)
        public Packing SelectedPacking { get; private set; }

        public ColumnEditForm(
            string title,
            List<EditField> fields,
            string report,
            PackingManager manager,
            string family,
            string packingName,
            bool predictiveModelling,
            string libraryPath,
            string soluteName)
        {
            _fields = fields;
            _manager = manager;
            _loadedLibraryPath = null;

            if (!string.IsNullOrWhiteSpace(libraryPath))
            {
                try
                {
                    _loadedLibraryPath = System.IO.Path.GetFullPath(libraryPath);
                }
                catch
                {
                    // Leave null so the user can correct the path in the editor.
                }
            }

            _predictiveWanted = predictiveModelling;
            Text = title;
            Size = new Size(560, 480);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            TopMost = true;   // the PME gives us no parent window, so avoid hiding behind it

            var tabs = new TabControl { Dock = DockStyle.Fill };

            // ---- Parameters tab ----
            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                AutoScroll = true,
                Padding = new Padding(10)
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));

            foreach (var f in _fields)
            {
                grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                grid.Controls.Add(new Label
                {
                    Text = f.Description,
                    AutoSize = true,
                    Anchor = AnchorStyles.Left,
                    MaximumSize = new Size(250, 0),
                    Margin = new Padding(3, 8, 3, 8)
                });
                var tb = new TextBox
                {
                    Text = f.Value.ToString("G6", CultureInfo.CurrentCulture),
                    Anchor = AnchorStyles.Left | AnchorStyles.Right
                };
                _boxes[f] = tb;
                grid.Controls.Add(tb);
            }

            var pageParams = new TabPage("Parameters");
            pageParams.Controls.Add(grid);

            // ---- Packing library path ----
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            grid.Controls.Add(new Label
            {
                Text = "Packing library JSON file",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(3, 8, 3, 8)
            });

            var libraryPanel = new Panel
            {
                Dock = DockStyle.Fill,
                Height = 28
            };

            _libraryPathBox = new TextBox
            {
                Text = libraryPath ?? "",
                Dock = DockStyle.Fill,
                Anchor = AnchorStyles.Left | AnchorStyles.Right
            };

            var browseButton = new Button
            {
                Text = "Browse...",
                Dock = DockStyle.Right,
                Width = 80
            };

            browseButton.Click += (s, e) =>
            {
                using (var dialog = new OpenFileDialog())
                {
                    dialog.Title = "Select packing library";
                    dialog.Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*";
                    dialog.CheckFileExists = true;
                    dialog.Multiselect = false;

                    string currentDir = System.IO.Path.GetDirectoryName(
                        _libraryPathBox.Text);

                    if (System.IO.Directory.Exists(currentDir))
                        dialog.InitialDirectory = currentDir;

                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        _libraryPathBox.Text = dialog.FileName;
                        ReloadLibrary(dialog.FileName);
                    }
                }
            };

            var reloadButton = new Button
            {
                Text = "Reload",
                Dock = DockStyle.Right,
                Width = 65
            };

            reloadButton.Click += (s, e) =>
            {
                ReloadLibrary(_libraryPathBox.Text);
            };

            libraryPanel.Controls.Add(_libraryPathBox);
            libraryPanel.Controls.Add(reloadButton);
            libraryPanel.Controls.Add(browseButton);

            grid.Controls.Add(libraryPanel);


            // ---- Solute name ----
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            grid.Controls.Add(new Label
            {
                Text = "Solute component name",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(3, 8, 3, 8)
            });

            _soluteNameBox = new TextBox
            {
                Text = soluteName ?? "",
                Dock = DockStyle.Fill,
                Anchor = AnchorStyles.Left | AnchorStyles.Right
            };

            grid.Controls.Add(_soluteNameBox);

            // ---- Packing tab ----
            var pagePacking = new TabPage("Packing");
            var pl = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 4,
                Padding = new Padding(10)
            };
            pl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
            pl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
            pl.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            pl.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            pl.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            pl.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            _familyBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right };
            _typeBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right };
            _predictiveBox = new CheckBox { Text = "Predictive modelling", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 3, 8) };

            _typeBox.FormattingEnabled = true;
            // packing object names
            _typeBox.Format += (s, e) =>
            {
                var p = e.ListItem as Packing;
                if (p != null) e.Value = p.Identity.Name;   
            };

            // predictive box handler
            _predictiveBox.CheckedChanged += (s, e) => { if (_predictiveBox.Enabled) _predictiveWanted = _predictiveBox.Checked; };

            _infoGrid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                RowHeadersVisible = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect
            };
            _infoGrid.Columns.Add("prop", "Property");
            _infoGrid.Columns.Add("val", "Value");

            pl.Controls.Add(new Label { Text = "Packing family", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 3, 8) }, 0, 0);
            pl.Controls.Add(_familyBox, 1, 0);
            pl.Controls.Add(new Label { Text = "Packing type", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 3, 8) }, 0, 1);
            pl.Controls.Add(_typeBox, 1, 1);
            pl.Controls.Add(_predictiveBox, 0, 2);
            pl.SetColumnSpan(_predictiveBox, 2);
            pl.Controls.Add(_infoGrid, 0, 3);
            pl.SetColumnSpan(_infoGrid, 2);
            pagePacking.Controls.Add(pl);

            // assign event handlers
            _familyBox.SelectedIndexChanged += (s, e) => FillTypes(null);
            _typeBox.SelectedIndexChanged += (s, e) => ShowPackingInfo();

            if (_manager != null)
            {
                foreach (string fam in _manager.GetFamilies()) _familyBox.Items.Add(fam);
                int fi = string.IsNullOrEmpty(family) ? -1 : _familyBox.FindStringExact(family);
                if (fi < 0 && _familyBox.Items.Count > 0) fi = 0;
                _familyBox.SelectedIndex = fi;          // triggers FillTypes
                if (fi >= 0) FillTypes(packingName);    // re-run to restore saved type
            }

            // ---- Results tab (read-only report) ----
            var pageRes = new TabPage("Results");
            pageRes.Controls.Add(new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                Dock = DockStyle.Fill,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Font = new Font(FontFamily.GenericMonospace, 9f),
                Text = report.Replace("\r\n", "\n").Replace("\n", "\r\n")
            });

            tabs.TabPages.Add(pageParams);
            tabs.TabPages.Add(pagePacking);
            tabs.TabPages.Add(pageRes);

            // ---- buttons ----
            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                FlowDirection = FlowDirection.RightToLeft,
                Height = 40,
                Padding = new Padding(5)
            };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
            var ok = new Button { Text = "OK" };
            ok.Click += OnOk;
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);

            Controls.Add(tabs);
            Controls.Add(buttons);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        private void FillTypes(string preferredName)
        {
            _typeBox.Items.Clear();
            string fam = _familyBox.SelectedItem as string;
            if (fam == null || _manager == null) { ShowPackingInfo(); return; }

            var packings = _manager.GetPackingsByFamily(fam);
            foreach (Packing p in packings) _typeBox.Items.Add(p);

            int idx = 0;
            if (preferredName != null)
                for (int i = 0; i < packings.Count; i++)
                    if (string.Equals(packings[i].Identity.Name, preferredName, StringComparison.OrdinalIgnoreCase))
                    { idx = i; break; }

            if (_typeBox.Items.Count > 0) _typeBox.SelectedIndex = idx;  // triggers ShowPackingInfo
            else ShowPackingInfo();
        }

        private void ShowPackingInfo()
        {
            _infoGrid.Rows.Clear();
            var p = _typeBox.SelectedItem as Packing;

            bool available = p?.PredictiveModel?.Available == true;
            _predictiveBox.Enabled = available;                    // set Enabled first, so the handler ignores the next line when greyed out
            _predictiveBox.Checked = available && _predictiveWanted;

            if (p == null) return;

            var rows = new List<KeyValuePair<string, string>>();
            Flatten(p, "", rows, 0);
            foreach (var r in rows) _infoGrid.Rows.Add(r.Key, r.Value);
        }

        // Lists simple properties, descending into nested objects (e.g. Identity) up to 2 levels
        private static void Flatten(object obj, string prefix, List<KeyValuePair<string, string>> rows, int depth)
        {
            foreach (var prop in obj.GetType().GetProperties())
            {
                if (prop.GetIndexParameters().Length > 0) continue;

                object value;
                try { value = prop.GetValue(obj, null); } catch { continue; }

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
                    continue;                                   // skip collections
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

        private void OnOk(object sender, EventArgs e)
        {
            bool allValid = true;
            var parsed = new Dictionary<EditField, double>();

            foreach (var kv in _boxes)
            {
                EditField f = kv.Key; TextBox tb = kv.Value;
                double v;
                string msg = null;

                if (!double.TryParse(tb.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out v) &&
                    !double.TryParse(tb.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                    msg = "Not a valid number.";
                else if (v < f.Min || v > f.Max)
                    msg = string.Format(CultureInfo.CurrentCulture,
                          "Value must be between {0:G6} and {1:G6}.", f.Min, f.Max);

                _err.SetError(tb, msg ?? "");
                if (msg != null) allValid = false; else parsed[f] = v;
            }

            // Validate packing library path
            string path = _libraryPathBox.Text.Trim();

            if (string.IsNullOrWhiteSpace(path))
            {
                _err.SetError(_libraryPathBox, "Please specify a packing library path.");
                return;
            }

            string fullPath;

            try
            {
                fullPath = System.IO.Path.GetFullPath(path);
            }
            catch (Exception ex)
            {
                _err.SetError(_libraryPathBox, "Invalid library path: " + ex.Message);
                return;
            }

            _err.SetError(_libraryPathBox, "");

            if (!string.Equals(
                fullPath,
                _loadedLibraryPath,
                StringComparison.OrdinalIgnoreCase))
            {
                ReloadLibrary(path);

                if (!string.Equals(
                    fullPath,
                    _loadedLibraryPath,
                    StringComparison.OrdinalIgnoreCase))
                    return;
            }

            // Validate solute name
            string solute = _soluteNameBox.Text.Trim();

            if (string.IsNullOrWhiteSpace(solute))
            {
                _err.SetError(_soluteNameBox, "Please specify a solute component.");
                allValid = false;
            }
            else
            {
                _err.SetError(_soluteNameBox, "");
            }

            if (!allValid) return;

            // Apply numerical values
            foreach (var kv in parsed)
                kv.Key.Value = kv.Value;

            // Apply string values
            LibraryPath = path;
            SoluteName = solute;

            SelectedPacking = _typeBox.SelectedItem as Packing;
            PredictiveModelling = _predictiveBox.Enabled && _predictiveBox.Checked;

            if (_typeBox.SelectedItem == null)
            {
                MessageBox.Show(
                    this,
                    "Please select a packing type.",
                    "Packing selection",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);

                return;
            }

            DialogResult = DialogResult.OK;
            Close();
        }

        private void ReloadLibrary(string path)
        {
            path = (path ?? "").Trim();

            if (string.IsNullOrWhiteSpace(path))
            {
                MessageBox.Show(
                    this,
                    "Please specify a packing library path.",
                    "Packing library",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            if (!System.IO.File.Exists(path))
            {
                MessageBox.Show(
                    this,
                    "The specified library file does not exist.",
                    "Packing library",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            try
            {
                // Remember current selection
                string oldFamily = _familyBox.SelectedItem as string;
                string oldPacking = (_typeBox.SelectedItem as Packing)?.Identity.Name;

                // Load the new library
                PackingManager newManager = PackingManager.Load(path);

                // Replace the manager only after successful loading
                _manager = newManager;
                _loadedLibraryPath = System.IO.Path.GetFullPath(path);

                // Refresh families
                _familyBox.BeginUpdate();
                try
                {
                    _familyBox.Items.Clear();

                    foreach (string family in _manager.GetFamilies())
                        _familyBox.Items.Add(family);
                }
                finally
                {
                    _familyBox.EndUpdate();
                }

                // Restore the previous family if it exists
                int familyIndex = oldFamily == null
                    ? -1
                    : _familyBox.FindStringExact(oldFamily);

                if (familyIndex < 0 && _familyBox.Items.Count > 0)
                    familyIndex = 0;

                _familyBox.SelectedIndex = familyIndex;

                // Restore the previous packing if possible
                if (familyIndex >= 0)
                    FillTypes(oldPacking);

                MessageBox.Show(
                    this,
                    "Packing library successfully loaded.\n\n" +
                    "Families: " + _familyBox.Items.Count,
                    "Packing library",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    this,
                    "Could not load packing library:\n\n" + ex.Message,
                    "Packing library error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }
    }
}