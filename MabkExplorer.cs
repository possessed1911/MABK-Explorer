using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using MabkLib;

namespace MabkExplorer {
    static class Program {
        public static readonly string OAuthTempDir = Path.Combine(Path.GetTempPath(), "MabkExplorer_OAuth");
        public static readonly string TokenFile    = Path.Combine(OAuthTempDir, "callback_token.txt");
        public static readonly string ErrorFile    = Path.Combine(OAuthTempDir, "callback_error.txt");
        public static readonly Encoding Utf8NoBom  = new UTF8Encoding(false);

        [STAThread]
        static int Main(string[] args) {
            if (args.Length >= 2 && args[0] == "--callback") {
                return HandleCallback(args[1]);
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string initialFile = (args.Length >= 1 && File.Exists(args[0])) ? args[0] : null;
            Application.Run(new MainForm(initialFile));
            return 0;
        }

        static int HandleCallback(string rawUri) {
            try {
                Directory.CreateDirectory(OAuthTempDir);
                string token, failureReason;
                if (LenovoKeyFetcher.TryParseOAuthCallbackUri(rawUri, out token, out failureReason)) {
                    string tmp = TokenFile + ".tmp";
                    File.WriteAllText(tmp, token, Utf8NoBom);
                    if (File.Exists(TokenFile)) File.Delete(TokenFile);
                    File.Move(tmp, TokenFile);
                    return 0;
                }
                File.WriteAllText(ErrorFile, failureReason, Utf8NoBom);
                return 1;
            } catch (Exception) {
                try { File.WriteAllText(ErrorFile, "Unable to process the login callback.", Utf8NoBom); } catch { }
                return 1;
            }
        }
    }

    sealed class VirtualNode {
        public string Name;
        public string VirtualPath;
        public bool IsFolder;
        public long Size;
        public long PackedSize;
        public uint? Crc32;
        public DateTime Created;
        public DateTime Modified;
        public string CategoryTag;
        public MabkResource Resource;
        public byte[] InlineBytes;
        public VirtualNode Parent;
        public readonly Dictionary<string, VirtualNode> ChildFolders = new Dictionary<string, VirtualNode>(StringComparer.OrdinalIgnoreCase);
        public readonly List<VirtualNode> ChildFiles = new List<VirtualNode>();

        public IEnumerable<VirtualNode> AllChildren() {
            foreach (var f in ChildFolders.Values) yield return f;
            foreach (var file in ChildFiles) yield return file;
        }
    }

    sealed class BufferedListView : ListView {
        public BufferedListView() { DoubleBuffered = true; }
    }

    sealed class NodeListSorter : IComparer {
        public int Column = 0;
        public SortOrder Order = SortOrder.Ascending;

        public int Compare(object x, object y) {
            var a = ((ListViewItem)x).Tag as VirtualNode;
            var b = ((ListViewItem)y).Tag as VirtualNode;
            if (a == null && b == null) return 0;
            if (a == null) return -1;
            if (b == null) return 1;
            if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;

            int cmp;
            switch (Column) {
                case 1: cmp = a.Size.CompareTo(b.Size); break;
                case 2: cmp = a.PackedSize.CompareTo(b.PackedSize); break;
                case 3:
                    uint ca = a.Crc32 ?? 0u;
                    uint cb = b.Crc32 ?? 0u;
                    cmp = ca.CompareTo(cb);
                    break;
                case 4:
                    string ta = a.IsFolder ? "Folder" : Path.GetExtension(a.Name);
                    string tb = b.IsFolder ? "Folder" : Path.GetExtension(b.Name);
                    cmp = string.Compare(ta, tb, StringComparison.OrdinalIgnoreCase);
                    break;
                case 5: cmp = a.Modified.CompareTo(b.Modified); break;
                case 6: cmp = a.Created.CompareTo(b.Created); break;
                default: cmp = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); break;
            }
            return Order == SortOrder.Descending ? -cmp : cmp;
        }
    }

    public class MainForm : Form {
        const string TagBackupInfo = "{AF7750C4-A38C-400F-9A9C-5C3DAC0CA829}";
        const string TagSMS        = "{C6E1253A-3ED6-41EF-B37B-454EA43CF0A4}";
        const string TagCallLogs   = "{89D4DB68-4258-4002-8557-E65959C558B3}";
        const string TagContacts   = "{5A60E6A0-35DE-4EA5-926E-96C15B54DDF6}";

        ToolStrip _toolStrip;
        ToolStripButton _btnOpen, _btnExtractSel, _btnExtractAll, _btnAddFiles, _btnUp, _btnInfo, _btnLogin, _btnClearFilter;
        ToolStripTextBox _txtFilter;
        TextBox _txtPath;
        SplitContainer _split;
        TreeView _tree;
        BufferedListView _list;
        StatusStrip _statusStrip;
        ToolStripStatusLabel _lblStatus;
        ToolStripProgressBar _progressBar;
        ToolStripButton _btnCancel;
        ContextMenuStrip _ctxMenu;
        ImageList _icons;
        readonly NodeListSorter _sorter = new NodeListSorter();
        readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        readonly object _ioLock = new object();
        MabkArchive _archive;
        byte[] _activeKey;
        byte[] _activeIV;
        string _activePassword;
        string _currentMabkPath;
        VirtualNode _rootNode;
        VirtualNode _currentFolder;
        DateTime _backupTimestamp = DateTime.Now;
        string _deviceSummary = "";
        Dictionary<string, object> _backupInfo;
        int _totalFilesCount = 0;
        long _totalArchiveBytes = 0;
        List<MabkResource> _allResources = new List<MabkResource>();
        CancellationTokenSource _cts;
        CancellationTokenSource _folderScanCts;
        bool _suppressTreeSelect = false;

        public MainForm(string initialFile) {
            Text = "MABK Explorer";
            Size = new Size(1120, 700);
            MinimumSize = new Size(760, 480);
            StartPosition = FormStartPosition.CenterScreen;
            AllowDrop = true;
            KeyPreview = true;

            BuildIcons();
            BuildUI();
            MabkCrypto.TryLoadCachedKeys(out _activeKey, out _activeIV);

            DragEnter += (s, e) => {
                if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
            };
            DragDrop += (s, e) => {
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths == null || paths.Length == 0) return;
                if (paths.Length == 1 && File.Exists(paths[0]) &&
                    string.Equals(Path.GetExtension(paths[0]), ".mabk", StringComparison.OrdinalIgnoreCase)) {
                    OpenArchiveAsync(paths[0], false);
                    return;
                }
                if (_rootNode != null && _cts == null) {
                    HandleDroppedItemsToAdd(paths);
                } else if (File.Exists(paths[0])) {
                    OpenArchiveAsync(paths[0], false);
                }
            };
            KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Back && !_txtFilter.Focused && _currentFolder != null && _currentFolder.Parent != null) {
                    NavigateTo(_currentFolder.Parent);
                    e.Handled = true;
                } else if (e.Control && e.KeyCode == Keys.O) {
                    PromptOpenFile();
                    e.Handled = true;
                } else if (e.Control && e.KeyCode == Keys.F) {
                    _txtFilter.Focus();
                    _txtFilter.SelectAll();
                    e.Handled = true;
                } else if (e.Control && e.KeyCode == Keys.I && _rootNode != null) {
                    ShowBackupInfoDialog();
                    e.Handled = true;
                }
            };
            FormClosing += (s, e) => {
                if (_folderScanCts != null) _folderScanCts.Cancel();
                if (_cts != null) _cts.Cancel();
                CloseArchive();
            };

            if (!string.IsNullOrEmpty(initialFile)) {
                Shown += (s, e) => OpenArchiveAsync(initialFile, false);
            }
        }

        void BuildIcons() {
            _icons = new ImageList { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit };

            var bmpFolder = new Bitmap(16, 16);
            using (var g = Graphics.FromImage(bmpFolder)) {
                g.Clear(Color.Transparent);
                using (var b1 = new SolidBrush(Color.FromArgb(245, 196, 67)))
                using (var p1 = new Pen(Color.FromArgb(190, 140, 30))) {
                    g.FillRectangle(b1, 1, 3, 6, 3);
                    g.FillRectangle(b1, 1, 5, 14, 9);
                    g.DrawRectangle(p1, 1, 5, 13, 8);
                }
            }
            _icons.Images.Add("folder", bmpFolder);

            var bmpFile = new Bitmap(16, 16);
            using (var g = Graphics.FromImage(bmpFile)) {
                g.Clear(Color.Transparent);
                using (var b = new SolidBrush(Color.White))
                using (var p = new Pen(Color.FromArgb(110, 120, 135))) {
                    g.FillRectangle(b, 3, 1, 10, 14);
                    g.DrawRectangle(p, 3, 1, 9, 13);
                    g.DrawLine(Pens.LightGray, 5, 5, 10, 5);
                    g.DrawLine(Pens.LightGray, 5, 8, 10, 8);
                    g.DrawLine(Pens.LightGray, 5, 11, 9, 11);
                }
            }
            _icons.Images.Add("file", bmpFile);

            var bmpInfo = new Bitmap(16, 16);
            using (var g = Graphics.FromImage(bmpInfo)) {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var b = new SolidBrush(Color.FromArgb(30, 115, 210))) {
                    g.FillEllipse(b, 1, 1, 14, 14);
                }
                using (var f = new Font("Segoe UI", 9.5f, FontStyle.Bold)) {
                    g.DrawString("i", f, Brushes.White, 5f, 0.5f);
                }
            }
            _icons.Images.Add("info", bmpInfo);
        }

        void BuildUI() {
            _toolStrip = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(4, 2, 4, 2) };
            _btnOpen = new ToolStripButton("Open...") { DisplayStyle = ToolStripItemDisplayStyle.Text };
            _btnExtractSel = new ToolStripButton("Extract Selected...") { DisplayStyle = ToolStripItemDisplayStyle.Text, Enabled = false };
            _btnExtractAll = new ToolStripButton("Extract All...") { DisplayStyle = ToolStripItemDisplayStyle.Text, Enabled = false };
            _btnAddFiles = new ToolStripButton("Add Files...") { DisplayStyle = ToolStripItemDisplayStyle.Text, Enabled = false };
            _btnUp = new ToolStripButton("Up") { DisplayStyle = ToolStripItemDisplayStyle.Text, Enabled = false };
            _btnInfo = new ToolStripButton("Info", _icons.Images["info"]) { DisplayStyle = ToolStripItemDisplayStyle.ImageAndText, Enabled = false, ToolTipText = "Show backup metadata & statistics (Ctrl+I)" };
            _btnLogin = new ToolStripButton("Login (Refresh Keys)") { DisplayStyle = ToolStripItemDisplayStyle.Text };
            _txtFilter = new ToolStripTextBox { Width = 200, ToolTipText = "Filter items in current folder (Ctrl+F)" };
            _btnClearFilter = new ToolStripButton("x") { DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = "Clear filter" };

            _btnOpen.Click += (s, e) => PromptOpenFile();
            _btnExtractSel.Click += (s, e) => ExtractSelected();
            _btnExtractAll.Click += (s, e) => ExtractAll();
            _btnAddFiles.Click += (s, e) => PromptAddFiles();
            _btnUp.Click += (s, e) => { if (_currentFolder != null && _currentFolder.Parent != null) NavigateTo(_currentFolder.Parent); };
            _btnInfo.Click += (s, e) => ShowBackupInfoDialog();
            _btnLogin.Click += (s, e) => RefreshKeysViaLoginAsync();
            _txtFilter.TextChanged += (s, e) => RenderCurrentFolder();
            _btnClearFilter.Click += (s, e) => _txtFilter.Clear();

            _toolStrip.Items.AddRange(new ToolStripItem[] {
                _btnOpen,
                new ToolStripSeparator(),
                _btnExtractSel,
                _btnExtractAll,
                _btnAddFiles,
                new ToolStripSeparator(),
                _btnUp,
                _btnInfo,
                new ToolStripSeparator(),
                _btnLogin,
                new ToolStripSeparator(),
                new ToolStripLabel("Filter:"),
                _txtFilter,
                _btnClearFilter
            });

            _txtPath = new TextBox {
                Dock = DockStyle.Top,
                ReadOnly = true,
                BackColor = SystemColors.Window,
                Font = new Font("Segoe UI", 9.5f)
            };

            _tree = new TreeView {
                Dock = DockStyle.Fill,
                ImageList = _icons,
                HideSelection = false,
                Font = new Font("Segoe UI", 9f)
            };
            _tree.AfterSelect += (s, e) => {
                if (_suppressTreeSelect) return;
                var node = e.Node != null ? e.Node.Tag as VirtualNode : null;
                if (node != null && node.IsFolder) {
                    _currentFolder = node;
                    _txtPath.Text = node.VirtualPath;
                    _btnUp.Enabled = node.Parent != null;
                    RenderCurrentFolder();
                }
            };

            _list = new BufferedListView {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = true,
                GridLines = false,
                SmallImageList = _icons,
                Font = new Font("Segoe UI", 9f),
                ListViewItemSorter = _sorter
            };
            _list.Columns.Add("Name", 300);
            _list.Columns.Add("Size", 95, HorizontalAlignment.Right);
            _list.Columns.Add("Stored Size", 95, HorizontalAlignment.Right);
            _list.Columns.Add("CRC32", 85);
            _list.Columns.Add("Type", 80);
            _list.Columns.Add("Modified", 145);
            _list.Columns.Add("Created", 145);

            _list.ColumnClick += (s, e) => {
                if (_sorter.Column == e.Column) {
                    _sorter.Order = _sorter.Order == SortOrder.Ascending ? SortOrder.Descending : SortOrder.Ascending;
                } else {
                    _sorter.Column = e.Column;
                    _sorter.Order = SortOrder.Ascending;
                }
                _list.Sort();
            };
            _list.SelectedIndexChanged += (s, e) => {
                _btnExtractSel.Enabled = (_rootNode != null && _list.SelectedItems.Count > 0 && _cts == null);
            };
            _list.DoubleClick += (s, e) => ActivateSelectedItem();

            _ctxMenu = new ContextMenuStrip();
            var mOpen = new ToolStripMenuItem("Open / Preview", null, (s, e) => ActivateSelectedItem());
            var mExtSel = new ToolStripMenuItem("Extract Selected...", null, (s, e) => ExtractSelected());
            var mExtAll = new ToolStripMenuItem("Extract All...", null, (s, e) => ExtractAll());
            var mAddFiles = new ToolStripMenuItem("Add Files...", null, (s, e) => PromptAddFiles());
            var mCopyPath = new ToolStripMenuItem("Copy Virtual Path", null, (s, e) => {
                if (_list.SelectedItems.Count > 0) {
                    var n = _list.SelectedItems[0].Tag as VirtualNode;
                    if (n != null) Clipboard.SetText(n.VirtualPath);
                }
            });
            _ctxMenu.Items.AddRange(new ToolStripItem[] { mOpen, new ToolStripSeparator(), mExtSel, mExtAll, mAddFiles, new ToolStripSeparator(), mCopyPath });
            _ctxMenu.Opening += (s, e) => {
                bool hasSel = _list.SelectedItems.Count > 0;
                mOpen.Enabled = _list.SelectedItems.Count == 1;
                mExtSel.Enabled = hasSel && _cts == null;
                mExtAll.Enabled = _rootNode != null && _cts == null;
                mAddFiles.Enabled = _rootNode != null && _cts == null;
                mCopyPath.Enabled = _list.SelectedItems.Count == 1;
            };
            _list.ContextMenuStrip = _ctxMenu;

            _split = new SplitContainer {
                Dock = DockStyle.Fill,
                SplitterDistance = 260,
                FixedPanel = FixedPanel.Panel1
            };
            _split.Panel1.Controls.Add(_tree);
            _split.Panel2.Controls.Add(_list);

            _statusStrip = new StatusStrip();
            _lblStatus = new ToolStripStatusLabel("Open a .mabk file (Ctrl+O or drag & drop)") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
            _progressBar = new ToolStripProgressBar { Width = 180, Visible = false };
            _btnCancel = new ToolStripButton("Cancel") { Visible = false };
            _btnCancel.Click += (s, e) => { if (_cts != null) _cts.Cancel(); };
            _statusStrip.Items.AddRange(new ToolStripItem[] { _lblStatus, _progressBar, _btnCancel });

            Controls.Add(_split);
            Controls.Add(_txtPath);
            Controls.Add(_toolStrip);
            Controls.Add(_statusStrip);
        }

        void PromptOpenFile() {
            using (var dlg = new OpenFileDialog {
                Title = "Open LMSA Backup Archive",
                Filter = "MABK Backups (*.mabk)|*.mabk|All Files (*.*)|*.*",
                InitialDirectory = Directory.Exists(@"C:\ProgramData\RSA\Backup") ? @"C:\ProgramData\RSA\Backup" : ""
            }) {
                if (dlg.ShowDialog(this) == DialogResult.OK) {
                    OpenArchiveAsync(dlg.FileName, false);
                }
            }
        }

        void SetBusy(bool busy, string statusText, bool showCancel = false) {
            _btnOpen.Enabled = !busy;
            _btnLogin.Enabled = !busy;
            _btnInfo.Enabled = !busy && _rootNode != null;
            _btnExtractAll.Enabled = !busy && _rootNode != null;
            _btnAddFiles.Enabled = !busy && _rootNode != null;
            _btnExtractSel.Enabled = !busy && _rootNode != null && _list.SelectedItems.Count > 0;
            _progressBar.Visible = busy;
            _btnCancel.Visible = busy && showCancel;
            if (!busy) {
                _progressBar.Style = ProgressBarStyle.Continuous;
                _progressBar.Value = 0;
            }
            if (statusText != null) _lblStatus.Text = statusText;
        }

        void CloseArchive() {
            lock (_ioLock) {
                if (_archive != null) {
                    try { _archive.Dispose(); } catch { }
                    _archive = null;
                }
            }
            _rootNode = null;
            _currentFolder = null;
            _backupInfo = null;
            _allResources.Clear();
        }

        async void RefreshKeysViaLoginAsync() {
            SetBusy(true, "Waiting for Lenovo ID login in browser...", true);
            _progressBar.Style = ProgressBarStyle.Marquee;
            var cts = new CancellationTokenSource();
            _cts = cts;
            try {
                byte[] k = null, iv = null;
                string failureReason = null;
                bool ok = await Task.Run(() => LenovoKeyFetcher.FetchKeysViaLogin(cts.Token, out k, out iv, out failureReason));
                _cts = null;
                if (ok) {
                    _activeKey = k;
                    _activeIV = iv;
                    SetBusy(false, "Encryption keys refreshed via Lenovo ID login.");
                    if (!string.IsNullOrEmpty(_currentMabkPath)) {
                        OpenArchiveAsync(_currentMabkPath, true);
                    }
                } else {
                    SetBusy(false, failureReason ?? "Lenovo ID login failed without a diagnostic.");
                }
            } catch (Exception ex) {
                _cts = null;
                SetBusy(false, "Login error (" + ex.GetType().Name + ").");
            }
        }

        async void OpenArchiveAsync(string path, bool skipLoginFallback) {
            CloseArchive();
            _tree.Nodes.Clear();
            _list.Items.Clear();
            _txtPath.Text = "";
            _currentMabkPath = path;
            Text = "MABK Explorer - " + Path.GetFileName(path);

            SetBusy(true, "Opening " + Path.GetFileName(path) + "...");
            _progressBar.Style = ProgressBarStyle.Marquee;

            try {
                var result = await Task.Run(() => LoadArchiveTree(path, skipLoginFallback));
                if (result == null) {
                    SetBusy(false, "Cancelled or failed to open archive.");
                    return;
                }

                _rootNode = result;
                _currentFolder = _rootNode;
                PopulateTree();
                NavigateTo(_rootNode);

                string summary = string.Format("{0} | {1} files ({2}) | {3}",
                    string.IsNullOrEmpty(_deviceSummary) ? Path.GetFileName(path) : _deviceSummary,
                    _totalFilesCount,
                    FormatSize(_totalArchiveBytes),
                    path);
                SetBusy(false, summary);
            } catch (Exception ex) {
                CloseArchive();
                SetBusy(false, "Error: " + ex.Message);
                MessageBox.Show(this, ex.Message, "Open Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        VirtualNode LoadArchiveTree(string path, bool skipLoginFallback) {
            MabkArchive archive = null;

            for (int attempt = 0; attempt < 2; attempt++) {
                try {
                    archive = new MabkArchive(path, _activeKey, _activeIV);
                    if (archive.IsPasswordProtected && !archive.CanRead) {
                        string pw = null;
                        Invoke(new Action(() => pw = PromptPassword(Path.GetFileName(path))));
                        if (pw == null) {
                            archive.Dispose();
                            return null;
                        }
                        if (!archive.CheckPassword(pw)) {
                            archive.Dispose();
                            throw new Exception("Incorrect backup password.");
                        }
                        _activePassword = pw;
                    } else {
                        _activePassword = null;
                    }
                    if (!archive.CanRead) throw new Exception("Archive cannot be read with current keys.");
                    break;
                } catch (Exception ex) {
                    if (archive != null) { try { archive.Dispose(); } catch { } archive = null; }
                    if (attempt == 0 && !skipLoginFallback) {
                        var res = DialogResult.No;
                        Invoke(new Action(() => {
                            res = MessageBox.Show(this,
                                "Default keys could not open this archive:\n" + ex.Message + "\n\nFetch keys via Lenovo ID login in browser?",
                                "Authentication Required", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                        }));
                        if (res == DialogResult.Yes) {
                            byte[] k, iv;
                            string failureReason;
                            if (LenovoKeyFetcher.FetchKeysViaLogin(CancellationToken.None, out k, out iv, out failureReason)) {
                                _activeKey = k;
                                _activeIV = iv;
                                continue;
                            }
                            throw new Exception("Lenovo ID login failed: " + failureReason);
                        }
                    }
                    throw;
                }
            }

            lock (_ioLock) { _archive = archive; }

            _backupTimestamp = ParseFallbackBackupDate(path);
            _deviceSummary = "";
            _backupInfo = null;
            _totalFilesCount = 0;
            _totalArchiveBytes = 0;
            _allResources = archive.LoadAllResources();

            var byParent = new Dictionary<int, List<MabkResource>>();
            foreach (var r in _allResources) {
                List<MabkResource> list;
                if (!byParent.TryGetValue(r.ParentId, out list)) {
                    list = new List<MabkResource>();
                    byParent[r.ParentId] = list;
                }
                list.Add(r);
            }

            var root = new VirtualNode { Name = Path.GetFileName(path), VirtualPath = "\\", IsFolder = true };
            List<MabkResource> topLevel;
            if (byParent.TryGetValue(0, out topLevel)) {
                foreach (var r in topLevel) {
                    if (string.Equals(r.Tag, TagBackupInfo, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(r.Value)) {
                        try {
                            var info = _json.Deserialize<Dictionary<string, object>>(r.Value);
                            _backupInfo = info;
                            object mObj, aObj, dObj, nObj;
                            string model = info.TryGetValue("ModelName", out mObj) && mObj != null ? mObj.ToString() : "";
                            string android = info.TryGetValue("AndroidVersion", out aObj) && aObj != null ? aObj.ToString() : "";
                            string notes = info.TryGetValue("Notes", out nObj) && nObj != null ? nObj.ToString() : "";
                            _deviceSummary = (model + (string.IsNullOrEmpty(android) ? "" : " (Android " + android + ")") + (string.IsNullOrEmpty(notes) ? "" : " - " + notes)).Trim();
                            DateTime parsed;
                            if ((info.TryGetValue("BackupDateTime", out dObj) || info.TryGetValue("DateTime", out dObj)) && dObj != null && DateTime.TryParse(dObj.ToString(), out parsed)) {
                                _backupTimestamp = parsed;
                            }
                            string pretty = FormatSimpleJson(info);
                            byte[] infoBytes = Program.Utf8NoBom.GetBytes(pretty);
                            root.ChildFiles.Add(new VirtualNode {
                                Name = "backup_info.json",
                                VirtualPath = "backup_info.json",
                                IsFolder = false,
                                Size = infoBytes.Length,
                                PackedSize = MabkCrypto.GetEncryptByteLength(r.Value.Length, false),
                                Crc32 = MabkCrc32.Compute(infoBytes),
                                Created = _backupTimestamp,
                                Modified = _backupTimestamp,
                                InlineBytes = infoBytes,
                                Parent = root
                            });
                            _totalFilesCount++;
                            _totalArchiveBytes += infoBytes.Length;
                        } catch { }
                    }
                }
                BuildVirtualTree(byParent, topLevel, null, root);
            }

            byte[] metaBytes = Program.Utf8NoBom.GetBytes(_json.Serialize(_allResources));
            root.ChildFiles.Add(new VirtualNode {
                Name = "metadata.json",
                VirtualPath = "metadata.json",
                IsFolder = false,
                Size = metaBytes.Length,
                PackedSize = Math.Max(0, archive.FileSize - archive.ResourceInfoOffset),
                Crc32 = MabkCrc32.Compute(metaBytes),
                Created = _backupTimestamp,
                Modified = _backupTimestamp,
                InlineBytes = metaBytes,
                Parent = root
            });
            _totalFilesCount++;
            _totalArchiveBytes += metaBytes.Length;

            ComputeFolderTotals(root);
            return root;
        }

        void BuildVirtualTree(Dictionary<int, List<MabkResource>> byParent, List<MabkResource> children, string topCategoryTag, VirtualNode root) {
            if (children == null) return;
            foreach (var res in children) {
                string categoryTag = topCategoryTag ?? res.Tag;

                if (res.AssociatedStreamSize > 0) {
                    _totalFilesCount++;
                    _totalArchiveBytes += res.AssociatedStreamSize;

                    if (!string.IsNullOrEmpty(res.Value) && res.Value.Contains("/")) {
                        string rel = res.Value.Replace('\\', '/');
                        const string emu = "/storage/emulated/0/";
                        if (rel.StartsWith(emu, StringComparison.OrdinalIgnoreCase)) rel = rel.Substring(emu.Length);
                        else rel = rel.TrimStart('/');

                        string[] parts = rel.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                        VirtualNode cur = GetOrCreateFolder(root, "Storage");
                        for (int i = 0; i < parts.Length - 1; i++) {
                            if (parts[i] == "." || parts[i] == "..") continue;
                            cur = GetOrCreateFolder(cur, SanitizeSegment(parts[i]));
                        }
                        string fileName = parts.Length > 0 ? SanitizeSegment(parts[parts.Length - 1]) : ("res_" + res.Id);
                        DateTime cDt, mDt;
                        GetStorageTimestamps(res, out cDt, out mDt);
                        AddFileNode(cur, fileName, res, categoryTag, cDt, mDt);
                    } else if (string.Equals(categoryTag, TagSMS, StringComparison.OrdinalIgnoreCase)) {
                        AddFileNode(GetOrCreateFolder(root, "SMS"), "sms_" + res.Id + ".json", res, categoryTag, _backupTimestamp, _backupTimestamp);
                    } else if (string.Equals(categoryTag, TagCallLogs, StringComparison.OrdinalIgnoreCase)) {
                        AddFileNode(GetOrCreateFolder(root, "CallLogs"), "call_" + res.Id + ".json", res, categoryTag, _backupTimestamp, _backupTimestamp);
                    } else if (string.Equals(categoryTag, TagContacts, StringComparison.OrdinalIgnoreCase)) {
                        AddFileNode(GetOrCreateFolder(root, "Contacts"), "contact_" + res.Id + ".vcf", res, categoryTag, _backupTimestamp, _backupTimestamp);
                    } else {
                        AddFileNode(GetOrCreateFolder(root, "Other_" + res.ParentId), "res_" + res.Id, res, categoryTag, _backupTimestamp, _backupTimestamp);
                    }
                }

                List<MabkResource> sub;
                if (byParent.TryGetValue(res.Id, out sub)) {
                    BuildVirtualTree(byParent, sub, categoryTag, root);
                }
            }
        }

        VirtualNode GetOrCreateFolder(VirtualNode parent, string name) {
            VirtualNode existing;
            if (parent.ChildFolders.TryGetValue(name, out existing)) return existing;
            string vp = parent.VirtualPath == "\\" ? name : (parent.VirtualPath + "\\" + name);
            var folder = new VirtualNode {
                Name = name,
                VirtualPath = vp,
                IsFolder = true,
                Parent = parent,
                Created = _backupTimestamp,
                Modified = _backupTimestamp
            };
            parent.ChildFolders[name] = folder;
            return folder;
        }

        void AddFileNode(VirtualNode parent, string fileName, MabkResource res, string categoryTag, DateTime cDt, DateTime mDt) {
            string vp = parent.VirtualPath == "\\" ? fileName : (parent.VirtualPath + "\\" + fileName);
            parent.ChildFiles.Add(new VirtualNode {
                Name = fileName,
                VirtualPath = vp,
                IsFolder = false,
                Size = res.AssociatedStreamSize,
                PackedSize = _archive.GetPackedSize(res.Id),
                Created = cDt,
                Modified = mDt,
                CategoryTag = categoryTag,
                Resource = res,
                Parent = parent
            });
        }

        long ComputeFolderTotals(VirtualNode folder) {
            long total = 0;
            long packed = 0;
            foreach (var sub in folder.ChildFolders.Values) {
                total += ComputeFolderTotals(sub);
                packed += sub.PackedSize;
            }
            foreach (var f in folder.ChildFiles) {
                total += f.Size;
                packed += f.PackedSize;
            }
            folder.Size = total;
            folder.PackedSize = packed;
            return total;
        }

        void PopulateTree() {
            _tree.BeginUpdate();
            _tree.Nodes.Clear();
            var rootTv = new TreeNode(_rootNode.Name, 0, 0) { Tag = _rootNode };
            AddTreeChildren(rootTv, _rootNode);
            _tree.Nodes.Add(rootTv);
            rootTv.Expand();
            _suppressTreeSelect = true;
            _tree.SelectedNode = rootTv;
            _suppressTreeSelect = false;
            _tree.EndUpdate();
        }

        void AddTreeChildren(TreeNode tvParent, VirtualNode vParent) {
            var folders = new List<VirtualNode>(vParent.ChildFolders.Values);
            folders.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            foreach (var f in folders) {
                var tvChild = new TreeNode(f.Name, 0, 0) { Tag = f };
                AddTreeChildren(tvChild, f);
                tvParent.Nodes.Add(tvChild);
            }
        }

        void NavigateTo(VirtualNode folder) {
            if (folder == null || !folder.IsFolder) return;
            _currentFolder = folder;
            _txtPath.Text = folder.VirtualPath;
            _btnUp.Enabled = folder.Parent != null;
            SelectTreeNodeByTag(_tree.Nodes, folder);
            RenderCurrentFolder();
        }

        bool SelectTreeNodeByTag(TreeNodeCollection nodes, VirtualNode target) {
            foreach (TreeNode tn in nodes) {
                if (ReferenceEquals(tn.Tag, target)) {
                    _suppressTreeSelect = true;
                    _tree.SelectedNode = tn;
                    tn.EnsureVisible();
                    _suppressTreeSelect = false;
                    return true;
                }
                if (SelectTreeNodeByTag(tn.Nodes, target)) return true;
            }
            return false;
        }

        void RenderCurrentFolder() {
            if (_folderScanCts != null) { _folderScanCts.Cancel(); _folderScanCts = null; }
            if (_currentFolder == null) return;
            string filter = _txtFilter.Text.Trim();
            bool hasFilter = !string.IsNullOrEmpty(filter);

            _list.BeginUpdate();
            _list.Items.Clear();

            var toScan = new List<VirtualNode>();
            foreach (var node in _currentFolder.AllChildren()) {
                if (hasFilter && node.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;

                string typeStr = node.IsFolder ? "Folder" : Path.GetExtension(node.Name);
                string crcStr = node.IsFolder ? "" : (node.Crc32.HasValue ? node.Crc32.Value.ToString("X8") : "...");
                var item = new ListViewItem(node.Name, node.IsFolder ? 0 : 1) { Tag = node };
                item.SubItems.Add(FormatSize(node.Size));
                item.SubItems.Add(FormatSize(node.PackedSize));
                item.SubItems.Add(crcStr);
                item.SubItems.Add(string.IsNullOrEmpty(typeStr) ? "File" : typeStr);
                item.SubItems.Add(node.Modified.ToString("yyyy-MM-dd HH:mm:ss"));
                item.SubItems.Add(node.Created.ToString("yyyy-MM-dd HH:mm:ss"));
                _list.Items.Add(item);

                if (!node.IsFolder && !node.Crc32.HasValue && node.Resource != null) {
                    toScan.Add(node);
                }
            }

            _list.Sort();
            _list.EndUpdate();
            _btnExtractSel.Enabled = false;

            if (toScan.Count > 0 && _archive != null) {
                var folder = _currentFolder;
                var cts = new CancellationTokenSource();
                _folderScanCts = cts;
                StartFolderMetadataAndCrcScan(folder, toScan, cts.Token);
            }
        }

        async void StartFolderMetadataAndCrcScan(VirtualNode folder, List<VirtualNode> nodes, CancellationToken ct) {
            try {
                await Task.Run(() => {
                    var batch = new List<VirtualNode>(16);
                    foreach (var node in nodes) {
                        if (ct.IsCancellationRequested) return;
                        try {
                            if (string.Equals(node.CategoryTag, TagSMS, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(node.CategoryTag, TagCallLogs, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(node.CategoryTag, TagContacts, StringComparison.OrdinalIgnoreCase)) {
                                byte[] data;
                                lock (_ioLock) {
                                    if (_archive == null) return;
                                    data = _archive.ReadResourceBytes(node.Resource.Id);
                                }
                                node.Crc32 = MabkCrc32.Compute(data);
                                DateTime dt = _backupTimestamp;
                                if (string.Equals(node.CategoryTag, TagContacts, StringComparison.OrdinalIgnoreCase)) {
                                    string fn = ExtractVCardFn(data, 80);
                                    if (fn != null) node.Name = fn + "_" + node.Resource.Id + ".vcf";
                                    dt = ExtractVCardRev(data, _backupTimestamp);
                                } else if (string.Equals(node.CategoryTag, TagSMS, StringComparison.OrdinalIgnoreCase)) {
                                    dt = ExtractSmsTimestamp(data, _backupTimestamp);
                                } else if (string.Equals(node.CategoryTag, TagCallLogs, StringComparison.OrdinalIgnoreCase)) {
                                    dt = ExtractCallLogTimestamp(data, _backupTimestamp);
                                }
                                node.Created = dt;
                                node.Modified = dt;
                            } else {
                                uint crc;
                                lock (_ioLock) {
                                    if (_archive == null) return;
                                    crc = _archive.ComputeStreamCrc32(node.Resource.Id, ct);
                                }
                                node.Crc32 = crc;
                            }
                            batch.Add(node);
                            if (batch.Count >= 12) {
                                var flush = new List<VirtualNode>(batch);
                                batch.Clear();
                                ApplyScanBatch(folder, flush, ct);
                            }
                        } catch (OperationCanceledException) {
                            return;
                        } catch { }
                    }
                    if (batch.Count > 0 && !ct.IsCancellationRequested) {
                        ApplyScanBatch(folder, batch, ct);
                    }
                }, ct);
            } catch (OperationCanceledException) { }
        }

        void ApplyScanBatch(VirtualNode folder, List<VirtualNode> updated, CancellationToken ct) {
            if (ct.IsCancellationRequested || IsDisposed) return;
            BeginInvoke(new Action(() => {
                if (ct.IsCancellationRequested || _currentFolder != folder || IsDisposed) return;
                _list.BeginUpdate();
                foreach (ListViewItem item in _list.Items) {
                    var n = item.Tag as VirtualNode;
                    if (n != null && updated.Contains(n)) {
                        item.Text = n.Name;
                        item.SubItems[3].Text = n.Crc32.HasValue ? n.Crc32.Value.ToString("X8") : "";
                        item.SubItems[5].Text = n.Modified.ToString("yyyy-MM-dd HH:mm:ss");
                        item.SubItems[6].Text = n.Created.ToString("yyyy-MM-dd HH:mm:ss");
                    }
                }
                _list.EndUpdate();
            }));
        }

        void ActivateSelectedItem() {
            if (_list.SelectedItems.Count != 1) return;
            var node = _list.SelectedItems[0].Tag as VirtualNode;
            if (node == null) return;
            if (node.IsFolder) NavigateTo(node);
            else PreviewFileAsync(node);
        }

        async void PreviewFileAsync(VirtualNode node) {
            SetBusy(true, "Extracting preview for " + node.Name + "...");
            _progressBar.Style = ProgressBarStyle.Marquee;
            try {
                string tempDir = Path.Combine(Path.GetTempPath(), "MabkExplorer_Preview");
                Directory.CreateDirectory(tempDir);
                string outFile = await Task.Run(() => ExtractSingleNodeToDir(node, tempDir, false));
                SetBusy(false, "Opened " + Path.GetFileName(outFile));
                Process.Start(new ProcessStartInfo(outFile) { UseShellExecute = true });
            } catch (Exception ex) {
                SetBusy(false, "Preview error: " + ex.Message);
                MessageBox.Show(this, ex.Message, "Preview Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        void ExtractSelected() {
            if (_list.SelectedItems.Count == 0) return;
            var nodes = new List<VirtualNode>();
            foreach (ListViewItem item in _list.SelectedItems) {
                var n = item.Tag as VirtualNode;
                if (n != null) nodes.Add(n);
            }
            using (var dlg = new FolderBrowserDialog { Description = "Select destination folder for selected items" }) {
                if (dlg.ShowDialog(this) == DialogResult.OK) RunBatchExtractAsync(nodes, dlg.SelectedPath, false);
            }
        }

        void ExtractAll() {
            if (_rootNode == null) return;
            using (var dlg = new FolderBrowserDialog { Description = "Select destination folder to extract entire backup" }) {
                if (dlg.ShowDialog(this) == DialogResult.OK) RunBatchExtractAsync(new List<VirtualNode> { _rootNode }, dlg.SelectedPath, true);
            }
        }

        string GetCurrentAndroidDestBase() {
            if (_currentFolder == null || _currentFolder.VirtualPath == "\\") {
                return "/storage/emulated/0/Download";
            }
            string vp = _currentFolder.VirtualPath.Replace('\\', '/').Trim('/');
            if (vp.Equals("Storage", StringComparison.OrdinalIgnoreCase)) return "/storage/emulated/0";
            if (vp.StartsWith("Storage/", StringComparison.OrdinalIgnoreCase)) {
                return "/storage/emulated/0/" + vp.Substring("Storage/".Length);
            }
            return "/storage/emulated/0/" + vp;
        }

        void PromptAddFiles() {
            if (_rootNode == null || string.IsNullOrEmpty(_currentMabkPath)) return;
            using (var dlg = new OpenFileDialog {
                Title = "Select files to add to " + GetCurrentAndroidDestBase(),
                Multiselect = true,
                Filter = "All Files (*.*)|*.*"
            }) {
                if (dlg.ShowDialog(this) == DialogResult.OK && dlg.FileNames.Length > 0) {
                    HandleDroppedItemsToAdd(dlg.FileNames);
                }
            }
        }

        void HandleDroppedItemsToAdd(string[] localPaths) {
            string destBase = GetCurrentAndroidDestBase();
            var items = new List<MabkFileToAdd>();
            foreach (string p in localPaths) {
                if (File.Exists(p)) {
                    var fi = new FileInfo(p);
                    items.Add(new MabkFileToAdd {
                        LocalPath = p,
                        AndroidPath = destBase.TrimEnd('/') + "/" + fi.Name,
                        Created = fi.CreationTime,
                        Modified = fi.LastWriteTime
                    });
                } else if (Directory.Exists(p)) {
                    string dirName = Path.GetFileName(p.TrimEnd('\\', '/'));
                    foreach (string f in Directory.GetFiles(p, "*", SearchOption.AllDirectories)) {
                        var fi = new FileInfo(f);
                        string rel = f.Substring(p.Length).TrimStart('\\', '/').Replace('\\', '/');
                        items.Add(new MabkFileToAdd {
                            LocalPath = f,
                            AndroidPath = destBase.TrimEnd('/') + "/" + dirName + "/" + rel,
                            Created = fi.CreationTime,
                            Modified = fi.LastWriteTime
                        });
                    }
                }
            }
            if (items.Count == 0) return;

            var confirm = MessageBox.Show(this,
                string.Format("Add {0} file(s) into:\n{1}\n\nArchive: {2}", items.Count, destBase, Path.GetFileName(_currentMabkPath)),
                "Add Files to Backup", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (confirm == DialogResult.Yes) {
                AddFilesAsync(items);
            }
        }

        async void AddFilesAsync(List<MabkFileToAdd> items) {
            string mabkPath = _currentMabkPath;
            string restorePath = _currentFolder != null ? _currentFolder.VirtualPath : "\\";
            if (_folderScanCts != null) { _folderScanCts.Cancel(); _folderScanCts = null; }
            CloseArchive();

            SetBusy(true, "Adding 0 / " + items.Count + "...");
            _progressBar.Style = ProgressBarStyle.Continuous;
            _progressBar.Maximum = items.Count;
            _progressBar.Value = 0;

            try {
                await Task.Run(() => {
                    MabkArchive.AddFiles(mabkPath, items, _activeKey, _activeIV, _activePassword, (done, total, name) => {
                        BeginInvoke(new Action(() => {
                            _progressBar.Value = Math.Min(done, _progressBar.Maximum);
                            _lblStatus.Text = string.Format("Adding {0} / {1}: {2}", done, total, name);
                        }));
                    });
                });

                SetBusy(false, "Added " + items.Count + " file(s). Reloading...");
                OpenArchiveAndNavigate(mabkPath, restorePath);
            } catch (Exception ex) {
                SetBusy(false, "Add failed: " + ex.Message);
                MessageBox.Show(this, ex.Message, "Add Files Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                OpenArchiveAsync(mabkPath, true);
            }
        }

        async void OpenArchiveAndNavigate(string path, string targetVirtualPath) {
            _tree.Nodes.Clear();
            _list.Items.Clear();
            _currentMabkPath = path;
            SetBusy(true, "Reloading " + Path.GetFileName(path) + "...");
            _progressBar.Style = ProgressBarStyle.Marquee;
            try {
                var result = await Task.Run(() => LoadArchiveTree(path, true));
                if (result == null) { SetBusy(false, "Failed to reload."); return; }
                _rootNode = result;
                PopulateTree();
                var target = FindFolderByVirtualPath(_rootNode, targetVirtualPath) ?? _rootNode;
                NavigateTo(target);
                string summary = string.Format("{0} | {1} files ({2}) | {3}",
                    string.IsNullOrEmpty(_deviceSummary) ? Path.GetFileName(path) : _deviceSummary,
                    _totalFilesCount, FormatSize(_totalArchiveBytes), path);
                SetBusy(false, summary);
            } catch (Exception ex) {
                SetBusy(false, "Reload error: " + ex.Message);
            }
        }

        static VirtualNode FindFolderByVirtualPath(VirtualNode root, string vp) {
            if (string.IsNullOrEmpty(vp) || vp == "\\") return root;
            VirtualNode cur = root;
            foreach (string seg in vp.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries)) {
                VirtualNode next;
                if (!cur.ChildFolders.TryGetValue(seg, out next)) return cur;
                cur = next;
            }
            return cur;
        }

        async void RunBatchExtractAsync(List<VirtualNode> roots, string destDir, bool includeMetadataJson) {
            var files = new List<VirtualNode>();
            foreach (var r in roots) CollectFiles(r, files);
            if (files.Count == 0) return;

            var cts = new CancellationTokenSource();
            _cts = cts;
            SetBusy(true, "Extracting 0 / " + files.Count + "...", true);
            _progressBar.Style = ProgressBarStyle.Continuous;
            _progressBar.Maximum = files.Count;
            _progressBar.Value = 0;

            int extracted = 0, errors = 0;
            try {
                await Task.Run(() => {
                    foreach (var f in files) {
                        if (cts.Token.IsCancellationRequested) break;
                        try {
                            string subDir = Path.Combine(destDir, f.Parent != null && f.Parent.VirtualPath != "\\" ? f.Parent.VirtualPath : "");
                            ExtractSingleNodeToDir(f, subDir, true);
                            extracted++;
                        } catch { errors++; }
                        int done = extracted + errors;
                        if (done % 10 == 0 || done == files.Count) {
                            BeginInvoke(new Action(() => {
                                _progressBar.Value = Math.Min(done, _progressBar.Maximum);
                                _lblStatus.Text = string.Format("Extracting {0} / {1} ({2} errors)...", done, files.Count, errors);
                            }));
                        }
                    }
                }, cts.Token);

                bool cancelled = cts.Token.IsCancellationRequested;
                _cts = null;
                SetBusy(false, cancelled
                    ? string.Format("Extraction cancelled ({0} extracted, {1} errors).", extracted, errors)
                    : string.Format("Extracted {0} files to {1} ({2} errors).", extracted, destDir, errors));
            } catch (Exception ex) {
                _cts = null;
                SetBusy(false, "Extraction error: " + ex.Message);
            }
        }

        static void CollectFiles(VirtualNode node, List<VirtualNode> acc) {
            if (!node.IsFolder) { acc.Add(node); return; }
            foreach (var f in node.ChildFolders.Values) CollectFiles(f, acc);
            foreach (var file in node.ChildFiles) acc.Add(file);
        }

        string ExtractSingleNodeToDir(VirtualNode node, string targetDir, bool uniqueName) {
            Directory.CreateDirectory(targetDir);
            if (node.InlineBytes != null) {
                string p = uniqueName ? GetUniqueFilePath(targetDir, node.Name) : Path.Combine(targetDir, node.Name);
                File.WriteAllBytes(p, node.InlineBytes);
                File.SetCreationTime(p, node.Created);
                File.SetLastWriteTime(p, node.Modified);
                return p;
            }

            if (string.Equals(node.CategoryTag, TagSMS, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(node.CategoryTag, TagCallLogs, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(node.CategoryTag, TagContacts, StringComparison.OrdinalIgnoreCase)) {
                byte[] smallData;
                lock (_ioLock) { smallData = _archive.ReadResourceBytes(node.Resource.Id); }
                string fileName = node.Name;
                DateTime dt = _backupTimestamp;
                if (string.Equals(node.CategoryTag, TagContacts, StringComparison.OrdinalIgnoreCase)) {
                    string fn = ExtractVCardFn(smallData, 80);
                    if (fn != null) fileName = fn + "_" + node.Resource.Id + ".vcf";
                    dt = ExtractVCardRev(smallData, _backupTimestamp);
                } else if (string.Equals(node.CategoryTag, TagSMS, StringComparison.OrdinalIgnoreCase)) {
                    dt = ExtractSmsTimestamp(smallData, _backupTimestamp);
                } else if (string.Equals(node.CategoryTag, TagCallLogs, StringComparison.OrdinalIgnoreCase)) {
                    dt = ExtractCallLogTimestamp(smallData, _backupTimestamp);
                }
                string p = uniqueName ? GetUniqueFilePath(targetDir, fileName) : Path.Combine(targetDir, fileName);
                File.WriteAllBytes(p, smallData);
                File.SetCreationTime(p, dt);
                File.SetLastWriteTime(p, dt);
                return p;
            }

            string outFile = uniqueName ? GetUniqueFilePath(targetDir, node.Name) : Path.Combine(targetDir, node.Name);
            lock (_ioLock) {
                using (var fs = File.Create(outFile)) {
                    _archive.CopyStreamTo(node.Resource.Id, fs);
                }
            }
            File.SetCreationTime(outFile, node.Created);
            File.SetLastWriteTime(outFile, node.Modified);
            return outFile;
        }

        void ShowBackupInfoDialog() {
            if (_rootNode == null) return;
            using (var dlg = new Form {
                Text = "Backup Info - " + _rootNode.Name,
                Size = new Size(560, 480),
                MinimumSize = new Size(420, 340),
                StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false
            }) {
                var lv = new ListView {
                    Dock = DockStyle.Fill,
                    View = View.Details,
                    FullRowSelect = true,
                    GridLines = true,
                    Font = new Font("Segoe UI", 9f)
                };
                lv.Columns.Add("Property", 160);
                lv.Columns.Add("Value", 360);

                Action<string, string> addRow = (k, v) => {
                    var it = new ListViewItem(k);
                    it.SubItems.Add(v ?? "");
                    lv.Items.Add(it);
                };

                if (_backupInfo != null) {
                    var preferred = new[] {
                        new[] { "ModelName", "Device Model" },
                        new[] { "Category", "Category" },
                        new[] { "AndroidVersion", "Android Version" },
                        new[] { "BuildNumber", "Build Number" },
                        new[] { "BackupDateTime", "Backup Date" },
                        new[] { "DateTime", "Backup Date" },
                        new[] { "Notes", "Notes" },
                        new[] { "Id", "Backup ID" },
                        new[] { "StoragePath", "Original Path" }
                    };
                    var shown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var pair in preferred) {
                        object val;
                        if (_backupInfo.TryGetValue(pair[0], out val) && val != null && !string.IsNullOrEmpty(val.ToString())) {
                            addRow(pair[1], val.ToString());
                            shown.Add(pair[0]);
                        }
                    }
                    foreach (var kv in _backupInfo) {
                        if (shown.Contains(kv.Key) || kv.Value == null) continue;
                        string s = kv.Value.ToString();
                        if (kv.Key == "StorageSize" && s == "0") continue;
                        addRow(kv.Key, s);
                    }
                }

                addRow("Current File", _currentMabkPath ?? "");
                if (_archive != null) {
                    addRow("Archive Size", FormatSize(_archive.FileSize));
                    addRow("Password Protected", _archive.IsPasswordProtected ? "Yes" : "No");
                }
                addRow("Total Files", _totalFilesCount.ToString());
                addRow("Size", FormatSize(_rootNode.Size));
                addRow("Stored Size", FormatSize(_rootNode.PackedSize));

                foreach (var catName in new[] { "Storage", "Contacts", "SMS", "CallLogs" }) {
                    VirtualNode catNode;
                    if (_rootNode.ChildFolders.TryGetValue(catName, out catNode)) {
                        int count = CountFilesRecursive(catNode);
                        addRow(catName, string.Format("{0} files ({1})", count, FormatSize(catNode.Size)));
                    }
                }

                var panel = new FlowLayoutPanel {
                    Dock = DockStyle.Bottom,
                    Height = 42,
                    FlowDirection = FlowDirection.RightToLeft,
                    Padding = new Padding(8, 6, 8, 6)
                };
                var btnClose = new Button { Text = "Close", Width = 80, DialogResult = DialogResult.OK };
                var btnCopy = new Button { Text = "Copy All", Width = 90 };
                btnCopy.Click += (s, e) => {
                    var sb = new StringBuilder();
                    foreach (ListViewItem it in lv.Items) {
                        sb.Append(it.Text).Append(": ").AppendLine(it.SubItems[1].Text);
                    }
                    Clipboard.SetText(sb.ToString());
                };
                panel.Controls.Add(btnClose);
                panel.Controls.Add(btnCopy);

                dlg.Controls.Add(lv);
                dlg.Controls.Add(panel);
                dlg.AcceptButton = btnClose;
                dlg.CancelButton = btnClose;
                dlg.ShowDialog(this);
            }
        }

        static int CountFilesRecursive(VirtualNode folder) {
            int c = folder.ChildFiles.Count;
            foreach (var sub in folder.ChildFolders.Values) c += CountFilesRecursive(sub);
            return c;
        }

        string PromptPassword(string fileName) {
            using (var f = new Form {
                Text = "Backup Password Required",
                Size = new Size(360, 145),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MaximizeBox = false,
                MinimizeBox = false
            }) {
                var lbl = new Label { Left = 12, Top = 12, Width = 320, Text = "Enter password for " + fileName + ":" };
                var tb = new TextBox { Left = 12, Top = 36, Width = 320, UseSystemPasswordChar = true };
                var ok = new Button { Text = "OK", Left = 176, Top = 70, Width = 75, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "Cancel", Left = 257, Top = 70, Width = 75, DialogResult = DialogResult.Cancel };
                f.Controls.AddRange(new Control[] { lbl, tb, ok, cancel });
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                return f.ShowDialog(this) == DialogResult.OK ? tb.Text : null;
            }
        }

        static DateTime ParseFallbackBackupDate(string mabkPath) {
            DateTime dt;
            if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(mabkPath), "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)) return dt;
            return File.GetLastWriteTime(mabkPath);
        }

        void GetStorageTimestamps(MabkResource res, out DateTime cDt, out DateTime mDt) {
            mDt = _backupTimestamp;
            cDt = DateTime.MinValue;
            if (res.Attributes != null) {
                string lm, cr;
                DateTime tmp;
                if (res.Attributes.TryGetValue("LastModifyDateTime", out lm) &&
                    DateTime.TryParseExact(lm, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out tmp)) mDt = tmp;
                if (res.Attributes.TryGetValue("CreateDateTime", out cr) &&
                    DateTime.TryParseExact(cr, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out tmp)) cDt = tmp;
            }
            if (cDt == DateTime.MinValue) cDt = mDt;
        }

        static string SanitizeSegment(string seg) {
            char[] invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(seg.Length);
            foreach (char c in seg) sb.Append((Array.IndexOf(invalid, c) >= 0 || c < 32) ? '_' : c);
            string clean = sb.ToString().Trim().TrimEnd('.');
            return string.IsNullOrEmpty(clean) ? "_" : clean;
        }

        static string GetUniqueFilePath(string dir, string fileName) {
            string candidate = Path.Combine(dir, fileName);
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
            string stem = Path.GetFileNameWithoutExtension(fileName);
            string ext = Path.GetExtension(fileName);
            for (int i = 1; ; i++) {
                string alt = Path.Combine(dir, stem + "_" + i + ext);
                if (!File.Exists(alt) && !Directory.Exists(alt)) return alt;
            }
        }

        static string ExtractVCardFn(byte[] bytes, int maxLen) {
            using (var sr = new StringReader(Encoding.UTF8.GetString(bytes))) {
                string line;
                while ((line = sr.ReadLine()) != null) {
                    if (line.StartsWith("FN:", StringComparison.OrdinalIgnoreCase)) {
                        string fn = line.Substring(3).Trim();
                        if (!string.IsNullOrEmpty(fn)) {
                            string clean = SanitizeSegment(fn);
                            return clean.Length > maxLen ? clean.Substring(0, maxLen) : clean;
                        }
                    }
                }
            }
            return null;
        }

        static DateTime ExtractVCardRev(byte[] bytes, DateTime fallback) {
            using (var sr = new StringReader(Encoding.UTF8.GetString(bytes))) {
                string line;
                while ((line = sr.ReadLine()) != null) {
                    if (line.StartsWith("REV:", StringComparison.OrdinalIgnoreCase)) {
                        DateTime dt;
                        if (DateTime.TryParse(line.Substring(4).Trim(), out dt)) return dt;
                        break;
                    }
                }
            }
            return fallback;
        }

        DateTime ExtractSmsTimestamp(byte[] bytes, DateTime fallback) {
            try {
                var obj = _json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(bytes));
                object d;
                long ms;
                if (obj != null && obj.TryGetValue("date", out d) && d != null && long.TryParse(d.ToString(), out ms)) {
                    return DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
                }
            } catch { }
            return fallback;
        }

        DateTime ExtractCallLogTimestamp(byte[] bytes, DateTime fallback) {
            try {
                var obj = _json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(bytes));
                object d;
                DateTime dt;
                if (obj != null && obj.TryGetValue("date", out d) && d != null &&
                    DateTime.TryParseExact(d.ToString(), "yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)) {
                    return dt;
                }
            } catch { }
            return fallback;
        }

        static string FormatSimpleJson(Dictionary<string, object> dict) {
            var sb = new StringBuilder();
            sb.AppendLine("{");
            int idx = 0;
            foreach (var kv in dict) {
                string val = kv.Value == null ? "null" : ("\"" + kv.Value.ToString().Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"");
                sb.Append("  \"").Append(kv.Key).Append("\": ").Append(val);
                if (++idx < dict.Count) sb.Append(",");
                sb.AppendLine();
            }
            sb.Append("}");
            return sb.ToString();
        }

        static string FormatSize(long bytes) {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("F1") + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / (1024.0 * 1024.0)).ToString("F2") + " MB";
            return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("F2") + " GB";
        }
    }
}
