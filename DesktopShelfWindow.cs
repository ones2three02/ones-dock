using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace LucDockApp
{
    public enum ShelfFileCategory
    {
        Image,
        Video,
        Audio,
        Document,
        Archive,
        Code,
        Folder,
        Shortcut,
        Other
    }

    internal class ShelfFileItem
    {
        public string FullPath;
        public string Name;
        public string DisplayName;
        public string Extension;
        public string BadgeText;
        public Color AccentColor;
        public bool IsDirectory;
        public long SizeBytes;
        public DateTime LastWriteUtc;
        public int SubItemCount;
        public ShelfFileCategory Category;
    }

    // =========================================================================
    // ZERO-LOCK, ZERO-LEAK DEDICATED STA THUMBNAIL & ICON ENGINE
    // - Images: read bytes with FileShare.ReadWrite|Delete -> MemoryStream ->
    //   BitmapCacheOption.OnLoad -> Freeze(). NEVER locks files on disk!
    // - Videos / Audio / HEIC / PDF: extracted via COM IShellItemImageFactory
    //   on a dedicated STA thread (100% Shell codec compatibility, zero UI lag!)
    // - LRU cache keyed by Path + LastWriteTimeUtc + Size (auto-invalidates!)
    // =========================================================================
    internal static class DesktopThumbLoader
    {
        private class ThumbJob
        {
            public string CacheKey;
            public string FullPath;
            public ShelfFileCategory Category;
            public int PixelSize;
            public Action<BitmapSource> Callback;
        }

        private static readonly object _cacheLock = new object();
        private static readonly Dictionary<string, BitmapSource> _cache = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
        private static readonly LinkedList<string> _lru = new LinkedList<string>();
        private const int MaxCacheEntries = 260;

        private static readonly BlockingCollection<ThumbJob> _queue = new BlockingCollection<ThumbJob>(new ConcurrentQueue<ThumbJob>());
        private static int _workerStarted;

        private static readonly HashSet<string> _directDecodeExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".ico", ".wdp"
        };

        private static void EnsureWorker()
        {
            if (Interlocked.CompareExchange(ref _workerStarted, 1, 0) != 0) return;
            var th = new Thread(() =>
            {
                foreach (var job in _queue.GetConsumingEnumerable())
                {
                    if (job == null) continue;
                    BitmapSource bmp = null;
                    try
                    {
                        bmp = TryGetCached(job.CacheKey);
                        if (bmp == null)
                        {
                            bmp = LoadBitmapOnSta(job.FullPath, job.Category, job.PixelSize);
                            if (bmp != null) StoreCached(job.CacheKey, bmp);
                        }
                    }
                    catch { }
                    if (job.Callback != null)
                    {
                        try { job.Callback(bmp); } catch { }
                    }
                }
            })
            {
                IsBackground = true,
                Name = "LucDock_ShelfThumbSTA"
            };
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        public static string BuildCacheKey(string fullPath, DateTime lastWriteUtc, int pixelSize)
        {
            return (fullPath ?? "") + "|" + lastWriteUtc.Ticks + "|" + pixelSize;
        }

        public static BitmapSource TryGetCached(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            lock (_cacheLock)
            {
                BitmapSource hit;
                if (_cache.TryGetValue(key, out hit)) return hit;
            }
            return null;
        }

        private static void StoreCached(string key, BitmapSource bmp)
        {
            if (string.IsNullOrEmpty(key) || bmp == null) return;
            lock (_cacheLock)
            {
                if (_cache.ContainsKey(key))
                {
                    _cache[key] = bmp;
                    return;
                }
                _cache[key] = bmp;
                _lru.AddLast(key);
                while (_lru.Count > MaxCacheEntries)
                {
                    string oldest = _lru.First.Value;
                    _lru.RemoveFirst();
                    _cache.Remove(oldest);
                }
            }
        }

        public static void RequestThumbnailAsync(ShelfFileItem item, int pixelSize, Action<BitmapSource> onLoaded)
        {
            if (item == null || string.IsNullOrEmpty(item.FullPath)) return;
            string key = BuildCacheKey(item.FullPath, item.LastWriteUtc, pixelSize);
            BitmapSource cached = TryGetCached(key);
            if (cached != null)
            {
                if (onLoaded != null) onLoaded(cached);
                return;
            }
            EnsureWorker();
            _queue.Add(new ThumbJob
            {
                CacheKey = key,
                FullPath = item.FullPath,
                Category = item.Category,
                PixelSize = pixelSize,
                Callback = onLoaded
            });
        }

        public static BitmapSource LoadImageNoLock(string path, int maxDecodeWidth)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            try
            {
                byte[] bytes;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length <= 0 || fs.Length > 48 * 1024 * 1024) return null;
                    bytes = new byte[fs.Length];
                    int readTotal = 0;
                    while (readTotal < bytes.Length)
                    {
                        int n = fs.Read(bytes, readTotal, bytes.Length - readTotal);
                        if (n <= 0) break;
                        readTotal += n;
                    }
                    if (readTotal <= 0) return null;
                }

                using (var ms = new MemoryStream(bytes))
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                    if (maxDecodeWidth > 0) bi.DecodePixelWidth = maxDecodeWidth;
                    bi.StreamSource = ms;
                    bi.EndInit();
                    bi.Freeze();
                    return bi;
                }
            }
            catch { return null; }
        }

        public static BitmapSource ExtractShellImage(string path, int size, bool thumbnailOnly)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                Guid iid = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");
                Native.IShellItemImageFactory factory;
                int hr = Native.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory);
                if (hr == 0 && factory != null)
                {
                    try
                    {
                        IntPtr hBitmap = IntPtr.Zero;
                        var flags = thumbnailOnly
                            ? (Native.SIIGBF.THUMBNAILONLY | Native.SIIGBF.BIGGERSIZEOK)
                            : (Native.SIIGBF.RESIZETOFIT | Native.SIIGBF.BIGGERSIZEOK);
                        hr = factory.GetImage(new Native.SIZE(size, size), flags, out hBitmap);
                        if ((hr != 0 || hBitmap == IntPtr.Zero) && !thumbnailOnly)
                            hr = factory.GetImage(new Native.SIZE(size, size), Native.SIIGBF.ICONONLY | Native.SIIGBF.BIGGERSIZEOK, out hBitmap);
                        if (hr == 0 && hBitmap != IntPtr.Zero)
                        {
                            try
                            {
                                var src = Imaging.CreateBitmapSourceFromHBitmap(
                                    hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                                src.Freeze();
                                return src;
                            }
                            finally { Native.DeleteObject(hBitmap); }
                        }
                    }
                    finally { Marshal.ReleaseComObject(factory); }
                }
            }
            catch { }
            return null;
        }

        private static BitmapSource LoadBitmapOnSta(string path, ShelfFileCategory cat, int pixelSize)
        {
            if (cat == ShelfFileCategory.Image)
            {
                string ext = System.IO.Path.GetExtension(path) ?? "";
                if (_directDecodeExts.Contains(ext))
                {
                    var direct = LoadImageNoLock(path, pixelSize);
                    if (direct != null) return direct;
                }
                // Handles .webp / .heic / .avif / .svg / .psd via Windows Shell codecs!
                var shImg = ExtractShellImage(path, pixelSize, true);
                if (shImg != null) return shImg;
                return ExtractShellImage(path, pixelSize, false);
            }

            if (cat == ShelfFileCategory.Video)
            {
                var vidThumb = ExtractShellImage(path, pixelSize, true);
                if (vidThumb != null) return vidThumb;
                return Native.GetHighResIcon(path, 128);
            }

            if (cat == ShelfFileCategory.Audio)
            {
                // Try embedded album art thumbnail first; if none exists, return null so Audio Card renders its sleek vinyl artwork!
                return ExtractShellImage(path, pixelSize, true);
            }

            // Documents, Folders, Archives, Code, Shortcuts -> crisp high-res Windows 11 system icon
            return Native.GetHighResIcon(path, 128);
        }
    }

    // =========================================================================
    // FLUENT 2 FROSTED INPUT DIALOG (Rename / New Folder — Zero WinForms Clutter)
    // =========================================================================
    internal class ShelfInputDialog : Window
    {
        public string ResultText { get; private set; }
        private readonly TextBox _input;
        private readonly TextBlock _errText;
        private readonly Func<string, string> _validator;

        public ShelfInputDialog(string title, string initialText, int selectLength, bool isDark, Func<string, string> validator)
        {
            _validator = validator;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Width = 372;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = L10n.UiFont;

            Color accent = isDark ? Color.FromRgb(76, 194, 255) : Color.FromRgb(0, 103, 192);
            Brush mainBr, subBr, tileIdle, tileHover, tileBorder, subtleBg, footerBg, sepBr;
            Color acDummy;

            var host = new Grid { Margin = new Thickness(12), UseLayoutRounding = false, SnapsToDevicePixels = false };
            FluentFlyoutTheme.BuildShell(host, isDark, out mainBr, out subBr, out tileIdle, out tileHover, out tileBorder, out subtleBg, out footerBg, out sepBr, out acDummy);

            var sp = new StackPanel { Margin = new Thickness(18, 16, 18, 16) };
            sp.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = mainBr,
                Margin = new Thickness(0, 0, 0, 10)
            });

            var boxWrap = new Border
            {
                CornerRadius = new CornerRadius(7),
                Background = isDark ? FrozenBrushCache.Get(Color.FromArgb(46, 0, 0, 0)) : FrozenBrushCache.Get(Color.FromArgb(245, 255, 255, 255)),
                BorderBrush = FrozenBrushCache.Get(accent),
                BorderThickness = new Thickness(1.4),
                Padding = new Thickness(10, 7, 10, 7)
            };
            _input = new TextBox
            {
                Text = initialText ?? "",
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                FontSize = 13,
                Foreground = mainBr,
                CaretBrush = mainBr
            };
            boxWrap.Child = _input;
            sp.Children.Add(boxWrap);

            _errText = new TextBlock
            {
                Text = "",
                FontSize = 11,
                Foreground = FrozenBrushCache.Get(Color.FromRgb(220, 38, 38)),
                Margin = new Thickness(2, 6, 0, 0),
                Visibility = Visibility.Collapsed
            };
            sp.Children.Add(_errText);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            var cancelBtn = BuildActionPill(L10n.T("dlg_cancel"), false, accent, mainBr, tileIdle, tileHover, tileBorder, () => { DialogResult = false; Close(); });
            var okBtn = BuildActionPill(L10n.T("dlg_ok"), true, accent, mainBr, tileIdle, tileHover, tileBorder, TryAccept);
            cancelBtn.Margin = new Thickness(0, 0, 8, 0);
            btnRow.Children.Add(cancelBtn);
            btnRow.Children.Add(okBtn);
            sp.Children.Add(btnRow);

            host.Children.Add(sp);
            Content = host;

            _input.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { e.Handled = true; TryAccept(); }
                else if (e.Key == Key.Escape) { e.Handled = true; DialogResult = false; Close(); }
            };
            Loaded += (s, e) =>
            {
                Activate();
                _input.Focus();
                if (selectLength > 0 && selectLength <= _input.Text.Length)
                    _input.Select(0, selectLength);
                else
                    _input.SelectAll();
            };
        }

        private void TryAccept()
        {
            string val = (_input.Text ?? "").Trim();
            if (_validator != null)
            {
                string err = _validator(val);
                if (!string.IsNullOrEmpty(err))
                {
                    _errText.Text = err;
                    _errText.Visibility = Visibility.Visible;
                    return;
                }
            }
            ResultText = val;
            DialogResult = true;
            Close();
        }

        private static Border BuildActionPill(string text, bool primary, Color accent, Brush mainBr, Brush idle, Brush hover, Brush border, Action onClick)
        {
            var bd = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(16, 6.5, 16, 6.5),
                Background = primary ? FrozenBrushCache.Get(accent) : idle,
                BorderBrush = primary ? FrozenBrushCache.Get(accent) : border,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = text,
                    FontSize = 12.5,
                    FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = primary ? Brushes.White : mainBr
                }
            };
            bd.MouseEnter += (s, e) => bd.Opacity = 0.86;
            bd.MouseLeave += (s, e) => bd.Opacity = 1.0;
            bd.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return bd;
        }
    }

    // =========================================================================
    // APPLE QUICKLOOK-INSPIRED INSTANT FROSTED PREVIEW LIGHTBOX
    // Supports High-Res Photos (with ←/→ Gallery Navigation), Text/Code Reader,
    // Folder Peek, and Rich Metadata Card — Zero File Lock, Instant Esc/Space Close!
    // =========================================================================
    internal class QuickLookWindow : Window
    {
        private readonly List<ShelfFileItem> _siblings;
        private int _index;
        private readonly bool _isDark;
        private readonly Action<string> _onOpenFolderInShelf;
        private readonly ScaleTransform _cardScale;
        private readonly TextBlock _titleText;
        private readonly TextBlock _metaText;
        private readonly ContentControl _bodyHost;
        private readonly StackPanel _extraActions;
        private readonly Border _prevBtn;
        private readonly Border _nextBtn;
        private readonly Brush _mainBr;
        private readonly Brush _subBr;
        private readonly Brush _subtleBg;
        private readonly Color _accent;
        private bool _closing;
        private BitmapSource _currentFullBitmap;
        private string _currentTextContent;

        public QuickLookWindow(List<ShelfFileItem> siblings, int startIndex, bool isDark, Action<string> onOpenFolderInShelf)
        {
            _siblings = siblings ?? new List<ShelfFileItem>();
            _index = Math.Max(0, Math.Min(Math.Max(0, _siblings.Count - 1), startIndex));
            _isDark = isDark;
            _onOpenFolderInShelf = onOpenFolderInShelf;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = FrozenBrushCache.Get(Color.FromArgb(135, 8, 12, 22));
            Topmost = true;
            ShowInTaskbar = false;
            WindowState = WindowState.Maximized;
            FontFamily = L10n.UiFont;

            var root = new Grid { Background = Brushes.Transparent };
            root.MouseLeftButtonDown += (s, e) => { if (e.OriginalSource == root) CloseSmooth(); };

            _cardScale = new ScaleTransform(0.95, 0.95);
            double maxW = Math.Min(980, SystemParameters.PrimaryScreenWidth * 0.80);
            double maxH = Math.Min(720, SystemParameters.PrimaryScreenHeight * 0.80);

            var host = new Grid
            {
                MaxWidth = maxW,
                MaxHeight = maxH,
                MinWidth = 440,
                MinHeight = 280,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(24),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _cardScale,
                UseLayoutRounding = false,
                SnapsToDevicePixels = false
            };

            Brush tileIdle, tileHover, tileBorder, footerBg, sepBr;
            FluentFlyoutTheme.BuildShell(host, isDark, out _mainBr, out _subBr, out tileIdle, out tileHover, out tileBorder, out _subtleBg, out footerBg, out sepBr, out _accent);

            var clip = new Border { CornerRadius = new CornerRadius(14), ClipToBounds = true };
            var dock = new DockPanel();

            // Header bar
            var hdr = new DockPanel { Margin = new Thickness(18, 13, 14, 10) };
            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(rightBtns, Dock.Right);

            _extraActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            rightBtns.Children.Add(_extraActions);

            var openBtn = BuildTopPill("\uE8A7", L10n.T("ql_open"), true, () =>
            {
                var cur = CurrentItem();
                if (cur == null) return;
                Topmost = false;
                if (cur.IsDirectory && _onOpenFolderInShelf != null)
                {
                    CloseSmooth();
                    _onOpenFolderInShelf(cur.FullPath);
                }
                else
                {
                    CloseSmooth();
                    DesktopShelfWindow.LaunchFileSafe(cur.FullPath);
                }
            });
            var revealBtn = BuildTopPill("\uED25", L10n.T("ql_locate"), false, () =>
            {
                var cur = CurrentItem();
                if (cur != null)
                {
                    Topmost = false;
                    CloseSmooth();
                    DesktopShelfWindow.RevealInExplorer(cur.FullPath);
                }
            });
            var closeBtn = BuildIconBtn("\uE8BB", L10n.T("tip_close_ql"), CloseSmooth);
            openBtn.Margin = new Thickness(6, 0, 6, 0);
            revealBtn.Margin = new Thickness(0, 0, 6, 0);
            rightBtns.Children.Add(openBtn);
            rightBtns.Children.Add(revealBtn);
            rightBtns.Children.Add(closeBtn);

            var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            _titleText = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = _mainBr, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = maxW - 310 };
            _metaText = new TextBlock { FontSize = 11, Foreground = _subBr, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            titleStack.Children.Add(_titleText);
            titleStack.Children.Add(_metaText);

            hdr.Children.Add(rightBtns);
            hdr.Children.Add(titleStack);
            DockPanel.SetDock(hdr, Dock.Top);

            // Body content area
            var bodyWrap = new Grid { Margin = new Thickness(16, 0, 16, 16), ClipToBounds = true };
            _bodyHost = new ContentControl { RenderTransform = new TranslateTransform(0, 0) };
            bodyWrap.Children.Add(_bodyHost);

            // Floating Prev / Next gallery pills
            _prevBtn = BuildNavArrow("\uE76B", HorizontalAlignment.Left, () => StepIndex(-1));
            _nextBtn = BuildNavArrow("\uE76C", HorizontalAlignment.Right, () => StepIndex(1));
            bodyWrap.Children.Add(_prevBtn);
            bodyWrap.Children.Add(_nextBtn);

            dock.Children.Add(hdr);
            dock.Children.Add(bodyWrap);
            clip.Child = dock;
            host.Children.Add(clip);
            root.Children.Add(host);
            Content = root;

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape || e.Key == Key.Space) { e.Handled = true; CloseSmooth(); }
                else if (e.Key == Key.Left) { e.Handled = true; StepIndex(-1); }
                else if (e.Key == Key.Right) { e.Handled = true; StepIndex(1); }
                else if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    var cur = CurrentItem();
                    if (cur != null) { CloseSmooth(); DesktopShelfWindow.LaunchFileSafe(cur.FullPath); }
                }
            };

            Loaded += (s, e) =>
            {
                Opacity = 0;
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
                var sc = new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                _cardScale.BeginAnimation(ScaleTransform.ScaleXProperty, sc);
                _cardScale.BeginAnimation(ScaleTransform.ScaleYProperty, sc);
                Activate();
                Focus();
                RenderCurrent();
            };
        }

        private ShelfFileItem CurrentItem()
        {
            if (_siblings == null || _siblings.Count == 0) return null;
            if (_index < 0 || _index >= _siblings.Count) return null;
            return _siblings[_index];
        }

        private void StepIndex(int delta)
        {
            if (_siblings.Count <= 1) return;
            _index = (_index + delta + _siblings.Count) % _siblings.Count;
            RenderCurrent();
            var tf = _bodyHost.RenderTransform as TranslateTransform;
            if (tf != null) FluentMotion.PlaySlideFadeIn(_bodyHost, tf, delta > 0 ? 28.0 : -28.0, 0, 195);
        }

        private void RenderCurrent()
        {
            var item = CurrentItem();
            if (item == null) return;

            _currentFullBitmap = null;
            _currentTextContent = null;
            _extraActions.Children.Clear();
            _prevBtn.Visibility = _siblings.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            _nextBtn.Visibility = _siblings.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

            _titleText.Text = item.Name;
            string sizeStr = item.IsDirectory
                ? L10n.F("ql_folder_items", item.SubItemCount)
                : DesktopShelfWindow.FormatFileSize(item.SizeBytes);
            _metaText.Text = L10n.F("ql_modified", sizeStr, item.LastWriteUtc.ToLocalTime());

            if (item.Category == ShelfFileCategory.Image)
            {
                RenderImagePreview(item);
            }
            else if (!item.IsDirectory && DesktopShelfWindow.IsTextPreviewable(item.Extension))
            {
                RenderTextPreview(item);
            }
            else if (item.IsDirectory)
            {
                RenderFolderPreview(item);
            }
            else
            {
                RenderRichMetaPreview(item);
            }
        }

        private void RenderImagePreview(ShelfFileItem item)
        {
            var img = new Image
            {
                Stretch = Stretch.Uniform,
                MaxWidth = Math.Min(900, SystemParameters.PrimaryScreenWidth * 0.74),
                MaxHeight = Math.Min(580, SystemParameters.PrimaryScreenHeight * 0.66),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

            var frame = new Border
            {
                CornerRadius = new CornerRadius(10),
                ClipToBounds = true,
                Background = FrozenBrushCache.Get(_isDark ? Color.FromArgb(40, 0, 0, 0) : Color.FromArgb(14, 15, 23, 42)),
                MinWidth = 360,
                MinHeight = 220,
                Child = img
            };
            _bodyHost.Content = frame;

            string capPath = item.FullPath;
            int capIdx = _index;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var bmp = DesktopThumbLoader.LoadImageNoLock(capPath, 1600);
                if (bmp == null) bmp = DesktopThumbLoader.ExtractShellImage(capPath, 1024, true);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_closing || _index != capIdx) return;
                    if (bmp != null)
                    {
                        _currentFullBitmap = bmp;
                        img.Source = bmp;
                        _metaText.Text = string.Format("{0} × {1}  ·  {2}  ·  {3:yyyy/MM/dd HH:mm}",
                            bmp.PixelWidth, bmp.PixelHeight,
                            DesktopShelfWindow.FormatFileSize(item.SizeBytes),
                            item.LastWriteUtc.ToLocalTime());

                        Border copyImgBtn = null;
                        copyImgBtn = BuildTopPill("\uE8C8", L10n.T("ql_copy_img"), false, () =>
                        {
                            try
                            {
                                if (_currentFullBitmap != null)
                                {
                                    Clipboard.SetImage(_currentFullBitmap);
                                    FlashPillLabel(copyImgBtn, L10n.T("ql_copied"), L10n.T("ql_copy_img"));
                                }
                            }
                            catch { }
                        });
                        _extraActions.Children.Add(copyImgBtn);
                    }
                }));
            });
        }

        private void RenderTextPreview(ShelfFileItem item)
        {
            string text = "";
            bool truncated = false;
            try
            {
                using (var fs = new FileStream(item.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    int maxBytes = 128 * 1024;
                    int toRead = (int)Math.Min(fs.Length, maxBytes);
                    truncated = fs.Length > maxBytes;
                    byte[] raw = new byte[toRead];
                    int read = fs.Read(raw, 0, toRead);
                    if (read > 0)
                    {
                        text = DecodeTextSmart(raw, read);
                        if (truncated) text += L10n.T("ql_text_trunc");
                    }
                }
            }
            catch { text = L10n.T("ql_text_err"); }

            _currentTextContent = text;
            Border copyTxtBtn = null;
            copyTxtBtn = BuildTopPill("\uE8C8", L10n.T("ql_copy_txt"), false, () =>
            {
                try
                {
                    if (!string.IsNullOrEmpty(_currentTextContent))
                    {
                        Clipboard.SetText(_currentTextContent);
                        FlashPillLabel(copyTxtBtn, L10n.T("ql_copied"), L10n.T("ql_copy_txt"));
                    }
                }
                catch { }
            });
            _extraActions.Children.Add(copyTxtBtn);

            var tb = new TextBox
            {
                Text = text,
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = _mainBr,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI"),
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(12, 10, 12, 10),
                Width = Math.Min(760, SystemParameters.PrimaryScreenWidth * 0.65),
                Height = Math.Min(500, SystemParameters.PrimaryScreenHeight * 0.56)
            };
            var box = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = FrozenBrushCache.Get(_isDark ? Color.FromArgb(65, 0, 0, 0) : Color.FromArgb(190, 255, 255, 255)),
                BorderBrush = FrozenBrushCache.Get(_isDark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(20, 15, 23, 42)),
                BorderThickness = new Thickness(1),
                Child = tb
            };
            _bodyHost.Content = box;
        }

        private static string DecodeTextSmart(byte[] raw, int len)
        {
            if (len >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
                return Encoding.UTF8.GetString(raw, 3, len - 3);
            if (len >= 2 && raw[0] == 0xFF && raw[1] == 0xFE)
                return Encoding.Unicode.GetString(raw, 2, len - 2);
            try
            {
                var strictUtf8 = new UTF8Encoding(false, true);
                return strictUtf8.GetString(raw, 0, len);
            }
            catch
            {
                return Encoding.Default.GetString(raw, 0, len);
            }
        }

        private void RenderFolderPreview(ShelfFileItem item)
        {
            var stack = new StackPanel { Width = 460, Margin = new Thickness(4) };
            try
            {
                var dirs = Directory.GetDirectories(item.FullPath);
                var files = Directory.GetFiles(item.FullPath);
                stack.Children.Add(new TextBlock
                {
                    Text = L10n.F("ql_folder_summary", dirs.Length, files.Length),
                    FontSize = 12,
                    Foreground = _subBr,
                    Margin = new Thickness(4, 0, 0, 10)
                });
                var list = new StackPanel();
                int shown = 0;
                foreach (var d in dirs.Take(12))
                {
                    list.Children.Add(BuildFolderEntryRow("\uE8B7", System.IO.Path.GetFileName(d), true, d));
                    shown++;
                }
                foreach (var f in files.Take(Math.Max(0, 16 - shown)))
                {
                    list.Children.Add(BuildFolderEntryRow("\uE8A5", System.IO.Path.GetFileName(f), false, f));
                }
                if (dirs.Length + files.Length == 0)
                    list.Children.Add(new TextBlock { Text = L10n.T("ql_folder_empty"), FontSize = 12.5, Foreground = _subBr, Margin = new Thickness(6, 12, 6, 12) });

                var sv = new ScrollViewer { MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list };
                stack.Children.Add(sv);
            }
            catch
            {
                stack.Children.Add(new TextBlock { Text = L10n.T("ql_folder_err"), FontSize = 12.5, Foreground = _subBr });
            }
            _bodyHost.Content = stack;
        }

        private Border BuildFolderEntryRow(string glyph, string name, bool isDir, string path)
        {
            var bd = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 0, 0, 3),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 13,
                Foreground = FrozenBrushCache.Get(isDir ? Color.FromRgb(217, 119, 6) : _accent),
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            row.Children.Add(new TextBlock { Text = name, FontSize = 12.5, Foreground = _mainBr, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 390 });
            bd.Child = row;
            bd.MouseEnter += (s, e) => bd.Background = _subtleBg;
            bd.MouseLeave += (s, e) => bd.Background = Brushes.Transparent;
            bd.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                CloseSmooth();
                if (isDir && _onOpenFolderInShelf != null) _onOpenFolderInShelf(path);
                else DesktopShelfWindow.LaunchFileSafe(path);
            };
            return bd;
        }

        private void RenderRichMetaPreview(ShelfFileItem item)
        {
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(28, 18, 28, 18), MaxWidth = 480 };
            var img = new Image { Width = 148, Height = 148, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 0, 16) };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            DesktopThumbLoader.RequestThumbnailAsync(item, 256, bmp =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (bmp != null) img.Source = bmp;
                    else img.Source = Native.GetHighResIcon(item.FullPath, 128);
                }));
            });
            sp.Children.Add(img);
            sp.Children.Add(new TextBlock
            {
                Text = item.Name,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = _mainBr,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });
            sp.Children.Add(new TextBlock
            {
                Text = L10n.F("ql_meta_fmt",
                    string.IsNullOrEmpty(item.BadgeText) ? L10n.T("sp_tag_file") : item.BadgeText,
                    DesktopShelfWindow.FormatFileSize(item.SizeBytes)),
                FontSize = 12,
                Foreground = _subBr,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            sp.Children.Add(new TextBlock
            {
                Text = item.FullPath,
                FontSize = 11,
                Foreground = _subBr,
                Opacity = 0.72,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            _bodyHost.Content = sp;
        }

        private void FlashPillLabel(Border pill, string tempText, string restoreText)
        {
            if (pill == null) return;
            var sp = pill.Child as StackPanel;
            if (sp == null || sp.Children.Count < 2) return;
            var tb = sp.Children[1] as TextBlock;
            if (tb == null) return;
            tb.Text = tempText;
            var dt = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
            dt.Tick += (s, e) => { dt.Stop(); if (!_closing) tb.Text = restoreText; };
            dt.Start();
        }

        private Border BuildTopPill(string glyph, string label, bool primary, Action onClick)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 11.5,
                Foreground = primary ? Brushes.White : _mainBr,
                Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            row.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11.5,
                FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = primary ? Brushes.White : _mainBr,
                VerticalAlignment = VerticalAlignment.Center
            });
            var bd = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 5, 10, 5),
                Background = primary ? FrozenBrushCache.Get(_accent) : _subtleBg,
                Cursor = Cursors.Hand,
                Child = row
            };
            FluentMotion.AttachHoverScale(bd, 1.04, 0.95);
            bd.MouseEnter += (s, e) => bd.Opacity = 0.88;
            bd.MouseLeave += (s, e) => bd.Opacity = 1.0;
            bd.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return bd;
        }

        private Border BuildIconBtn(string glyph, string tip, Action onClick)
        {
            var bd = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(7),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = glyph,
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 11,
                    Foreground = _mainBr,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            FluentMotion.AttachHoverScale(bd, 1.10, 0.92);
            bd.MouseEnter += (s, e) => bd.Background = _subtleBg;
            bd.MouseLeave += (s, e) => bd.Background = Brushes.Transparent;
            bd.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return bd;
        }

        private Border BuildNavArrow(string glyph, HorizontalAlignment align, Action onClick)
        {
            var bd = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(17),
                HorizontalAlignment = align,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 6, 0),
                Background = FrozenBrushCache.Get(Color.FromArgb(148, 15, 23, 42)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(60, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Opacity = 0.72,
                Child = new TextBlock
                {
                    Text = glyph,
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 13,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            FluentMotion.AttachHoverScale(bd, 1.12, 0.90);
            bd.MouseEnter += (s, e) => bd.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(110)));
            bd.MouseLeave += (s, e) => bd.BeginAnimation(OpacityProperty, new DoubleAnimation(0.72, TimeSpan.FromMilliseconds(140)));
            bd.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return bd;
        }

        public void CloseSmooth()
        {
            if (_closing) return;
            _closing = true;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var sc = new DoubleAnimation(0.95, TimeSpan.FromMilliseconds(120)) { EasingFunction = ease };
            _cardScale.BeginAnimation(ScaleTransform.ScaleXProperty, sc);
            _cardScale.BeginAnimation(ScaleTransform.ScaleYProperty, sc);
            var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(120)) { EasingFunction = ease };
            fade.Completed += (s, e) => { try { Close(); } catch { } };
            BeginAnimation(OpacityProperty, fade);
        }
    }

    // =========================================================================
    // DESKTOP FILE ZONE ("桌面文件专区") — PINNED TO WALLPAPER LAYER
    // - Full-bleed textless photo/video gallery (hover reveals clean caption!)
    // - Elegant music vinyl & tinted document/folder cards with instant legibility
    // - Bidirectional Drag-In, Drag-Out (WeChat / Browser / Dock Recycle Bin),
    //   Drop-Into-Folder, Breadcrumb Subfolder Browsing, Space QuickLook,
    //   Ctrl+V File & Screenshot Paste, F2 Fluent Rename, Delete to Recycle Bin!
    // =========================================================================
    public class DesktopShelfWindow : Window
    {
        private const int WM_WINDOWPOSCHANGING = 0x0046;
        private const int GWL_HWNDPARENT = -8;
        private static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_NOZORDER = 0x0004;

        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPOS
        {
            public IntPtr hwnd;
            public IntPtr hwndInsertAfter;
            public int x, y, cx, cy;
            public uint flags;
        }

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string cls, string title);

        private static IntPtr FindDesktopHostHwnd()
        {
            IntPtr progman = Native.FindWindow("Progman", null);
            IntPtr defView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView != IntPtr.Zero) return progman;
            IntPtr worker = IntPtr.Zero;
            while (true)
            {
                worker = FindWindowEx(IntPtr.Zero, worker, "WorkerW", null);
                if (worker == IntPtr.Zero) break;
                defView = FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (defView != IntPtr.Zero) return worker;
            }
            return progman;
        }

        private static readonly HashSet<string> _imgExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif", ".ico", ".tif", ".tiff", ".heic", ".avif" };

        private static readonly HashSet<string> _vidExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".flv", ".m4v", ".ts" };

        private static readonly HashSet<string> _audExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".flac", ".wav", ".m4a", ".ogg", ".aac", ".ape", ".wma", ".opus", ".alac", ".dsf" };

        private static readonly HashSet<string> _docExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".md", ".rtf", ".csv", ".wps", ".et", ".dps", ".epub", ".pages", ".numbers", ".key" };

        private static readonly HashSet<string> _arcExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".iso" };

        private static readonly HashSet<string> _codeExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".cs", ".py", ".js", ".ts", ".jsx", ".tsx", ".json", ".xml", ".html", ".htm", ".css", ".bat", ".cmd", ".ps1", ".sh", ".sql", ".c", ".cpp", ".h", ".hpp", ".java", ".go", ".rs", ".yaml", ".yml", ".ini", ".log" };

        private static readonly HashSet<string> _textPreviewExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".md", ".json", ".xml", ".csv", ".cs", ".py", ".js", ".ts", ".jsx", ".tsx", ".html", ".htm", ".css", ".bat", ".cmd", ".ps1", ".sh", ".sql", ".c", ".cpp", ".h", ".hpp", ".java", ".go", ".rs", ".yaml", ".yml", ".ini", ".log", ".cfg", ".conf", ".gitignore" };

        private static readonly HashSet<string> _tempIgnoreExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".tmp", ".crdownload", ".part", ".partial", ".download", ".bak" };

        private readonly DockPrefs _prefs;
        private readonly Action _onPositionChanged;
        private readonly Action _onOpenShelfSettings;
        private ResourceDictionary _menuRes;

        private IntPtr _hwnd = IntPtr.Zero;
        private string _currentDir;
        private string _lastRootDir;
        private string _activeCategory = "all"; // "all", "image", "doc", "media", "folder"
        private string _searchQuery = "";
        private bool _searchVisible;
        private string _selectedPath;
        private List<ShelfFileItem> _allItems = new List<ShelfFileItem>();
        private List<ShelfFileItem> _visibleItems = new List<ShelfFileItem>();

        private FileSystemWatcher _watcher;
        private readonly DispatcherTimer _debounceTimer;
        private readonly DispatcherTimer _fallbackPollTimer;
        private int _scanGen;

        // Drag-out & drop state
        private Point _dragStartPt;
        private bool _dragArmed;
        private bool _dragLaunched;
        private string _dragItemPath;
        private string _hoveredPath;
        private bool _isInternalDrag;

        // UI Elements
        private readonly Grid _rootHost;
        private Border _dropOverlay;
        private TextBlock _dropOverlayText;
        private TextBox _searchBox;
        private WrapPanel _cardsPanel;
        private ScrollViewer _cardsScroll;
        private TextBlock _emptyHintText;
        private Border _shellChromeWrap;
        private bool _isDark;
        private Brush _mainBr;
        private Brush _subBr;
        private Brush _subtleBg;
        private Brush _cardIdleBg;
        private Brush _cardHoverBg;
        private Brush _cardBorderBr;
        private Color _accentColor;
        private readonly Dictionary<string, Border> _cardByPath = new Dictionary<string, Border>(StringComparer.OrdinalIgnoreCase);
        private DateTime _lastClickUtc = DateTime.MinValue;
        private string _lastClickPath = "";

        public DesktopShelfWindow(DockPrefs prefs, Action onPositionChanged, Action onOpenShelfSettings)
        {
            _prefs = prefs;
            _onPositionChanged = onPositionChanged;
            _onOpenShelfSettings = onOpenShelfSettings;
            _menuRes = FluentFlyoutTheme.BuildContextMenuResources(_prefs.Theme == "dark");
            _currentDir = GetRootDirectory();
            _lastRootDir = _currentDir;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            AllowDrop = true;
            FontFamily = L10n.UiFont;

            _rootHost = new Grid { Margin = new Thickness(12), UseLayoutRounding = false, SnapsToDevicePixels = false };
            Content = _rootHost;

            _debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            _debounceTimer.Tick += (s, e) => { _debounceTimer.Stop(); RefreshDirectoryAsync(); };

            // Gentle safety net every 12s in case a shell rename/delete skipped FSW
            _fallbackPollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
            _fallbackPollTimer.Tick += (s, e) => { if (IsVisible && !_prefs.ShelfCollapsed) RefreshDirectoryAsync(true); };

            DragEnter += OnShelfDragEnterOrOver;
            DragOver += OnShelfDragEnterOrOver;
            DragLeave += OnShelfDragLeave;
            Drop += OnShelfDrop;
            PreviewKeyDown += OnShelfKeyDown;

            SourceInitialized += (s, e) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                long ex = Native.GetWindowLongPtr64(_hwnd, Native.GWL_EXSTYLE).ToInt64();
                Native.SetWindowLongPtr64(_hwnd, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_TOOLWINDOW));
                IntPtr deskHost = FindDesktopHostHwnd();
                if (deskHost != IntPtr.Zero)
                    Native.SetWindowLongPtr64(_hwnd, GWL_HWNDPARENT, deskHost);
                var src = HwndSource.FromHwnd(_hwnd);
                if (src != null) src.AddHook(WndProc);
                PinToDesktopLayer();
            };

            Closed += (s, e) =>
            {
                StopWatcher();
                _debounceTimer.Stop();
                _fallbackPollTimer.Stop();
                if (_hwnd != IntPtr.Zero)
                {
                    try
                    {
                        var src = HwndSource.FromHwnd(_hwnd);
                        if (src != null) src.RemoveHook(WndProc);
                    }
                    catch { }
                }
            };

            ApplyPrefs();
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_WINDOWPOSCHANGING)
            {
                var wp = (WINDOWPOS)Marshal.PtrToStructure(lParam, typeof(WINDOWPOS));
                if (wp.hwndInsertAfter != HWND_BOTTOM)
                {
                    wp.flags |= SWP_NOZORDER;
                    Marshal.StructureToPtr(wp, lParam, true);
                }
            }
            return IntPtr.Zero;
        }

        public void PinToDesktopLayer()
        {
            if (_hwnd != IntPtr.Zero)
                SetWindowPos(_hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        public string GetRootDirectory()
        {
            string custom = (_prefs.ShelfCustomPath ?? "").Trim();
            if (!string.IsNullOrEmpty(custom) && Directory.Exists(custom))
                return custom;
            return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        }

        private bool IsAtRoot()
        {
            string root = GetRootDirectory().TrimEnd('\\', '/');
            string cur = (_currentDir ?? "").TrimEnd('\\', '/');
            return string.Equals(root, cur, StringComparison.OrdinalIgnoreCase);
        }

        public void ApplyPrefs()
        {
            if (!_prefs.ShelfEnabled)
            {
                StopWatcher();
                _fallbackPollTimer.Stop();
                if (IsVisible) Hide();
                return;
            }

            string root = GetRootDirectory();
            if (!string.Equals(root, _lastRootDir, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrEmpty(_currentDir) || !Directory.Exists(_currentDir))
            {
                _currentDir = root;
                _lastRootDir = root;
            }

            RebuildShellChrome();
            if (!IsVisible) Show();
            PinToDesktopLayer();
            ApplyPositionClamped();
            AttachWatcher(_currentDir);
            _fallbackPollTimer.Start();
            RefreshDirectoryAsync();
        }

        public void ClampToScreen()
        {
            ApplyPositionClamped();
        }

        private double ComputeExpectedPanelWidth()
        {
            if (_prefs.ShelfCollapsed) return 172;
            int cols = Math.Max(2, Math.Min(6, _prefs.ShelfColumns));
            double tile = Math.Max(68, Math.Min(124, _prefs.ShelfTileSize));
            return cols * (tile + 10) + 36;
        }

        private void ApplyPositionClamped()
        {
            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;
            double pw = ComputeExpectedPanelWidth() + 24;
            double ph = ActualHeight > 40 ? ActualHeight : (_prefs.ShelfCollapsed ? 66 : Math.Min(_prefs.ShelfMaxHeight + 110, sh - 160));

            if (Math.Abs(_prefs.ShelfX + 1.0) < 0.01)
            {
                // Sentinel -1: default auto right-top on primary screen
                double targetX = Math.Max(20, sw - pw - 28);
                double targetY = Math.Abs(_prefs.ShelfY + 1.0) < 0.01 ? 44 : _prefs.ShelfY;
                Left = Math.Max(6, Math.Min(sw - Math.Min(pw, sw - 12) - 6, targetX));
                Top = Math.Max(6, Math.Min(sh - Math.Min(ph, sh - 120) - 96, targetY));
            }
            else
            {
                // User-dragged position: clamp across full multi-monitor VirtualScreen (supports negative-coord secondary monitors!)
                double cx, cy;
                ThemePalette.ClampToVirtualScreen(_prefs.ShelfX, _prefs.ShelfY, Math.Min(pw, sw - 12), Math.Min(ph, sh - 100), 6, out cx, out cy);
                Left = cx;
                Top = cy;
            }
        }

        private void StartDragShelfWindow()
        {
            try
            {
                DragMove();
                _prefs.ShelfX = Math.Round(Left);
                _prefs.ShelfY = Math.Round(Top);
                if (_onPositionChanged != null) _onPositionChanged();
                PinToDesktopLayer();
            }
            catch { }
        }

        // =========================================================================
        // CHROME & SURFACE BUILDER (glass / ambient / frameless x light/peach/ocean/dark)
        // =========================================================================
        private void RebuildShellChrome()
        {
            FontFamily = L10n.UiFont;
            _rootHost.Children.Clear();
            _cardByPath.Clear();

            string theme = _prefs.Theme ?? "light";
            string style = _prefs.ShelfStyle ?? "glass";
            _isDark = (theme == "dark");
            _menuRes = FluentFlyoutTheme.BuildContextMenuResources(theme);
            _accentColor = ThemePalette.GetAccentColor(theme);

            Color fTop, fBot, sTop, sBot, oLine, tMain, tSub, dotN;
            double glassOp = style == "ambient" ? Math.Min(0.46, _prefs.GlassOpacity * 0.52) : _prefs.GlassOpacity;
            ThemePalette.GetGlassColors(theme, glassOp, out fTop, out fBot, out sTop, out sBot, out oLine, out tMain, out tSub, out dotN);

            bool isFrameless = (style == "frameless");
            bool lightTextOnWall = isFrameless && ((_prefs.WidgetStyle ?? "").Contains("white") || _isDark);

            _mainBr = FrozenBrushCache.Get(lightTextOnWall ? Color.FromArgb(248, 255, 255, 255) : tMain);
            _subBr = FrozenBrushCache.Get(lightTextOnWall ? Color.FromArgb(205, 241, 245, 249) : tSub);
            _subtleBg = FrozenBrushCache.Get(
                (lightTextOnWall || _isDark) ? Color.FromArgb(34, 255, 255, 255) : Color.FromArgb(16, 15, 23, 42));
            _cardIdleBg = FrozenBrushCache.Get(
                isFrameless
                    ? (_isDark ? Color.FromArgb(135, 24, 30, 42) : Color.FromArgb(196, 255, 255, 255))
                    : (_isDark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(156, 255, 255, 255)));
            _cardHoverBg = FrozenBrushCache.Get(
                _isDark ? Color.FromArgb(52, 255, 255, 255) : Color.FromArgb(242, 255, 255, 255));
            _cardBorderBr = FrozenBrushCache.Get(
                (lightTextOnWall || _isDark) ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(22, 15, 23, 42));

            if (_prefs.ShelfCollapsed)
            {
                BuildCollapsedCapsule(fTop, fBot, sTop, sBot, oLine);
                return;
            }

            double panelW = ComputeExpectedPanelWidth();
            var shellGrid = new Grid { Width = panelW };

            if (!isFrameless)
            {
                // Feathered elevation shadow + live DWM Acrylic backdrop + Sequoia translucent glass surface
                shellGrid.Children.Add(new Rectangle { RadiusX = 24, RadiusY = 24, Margin = new Thickness(-7, -2, -7, -10), Fill = FrozenBrushCache.Get(Color.FromArgb(5, 0, 0, 0)), IsHitTestVisible = false });
                shellGrid.Children.Add(new Rectangle { RadiusX = 21, RadiusY = 21, Margin = new Thickness(-4, -1, -4, -6), Fill = FrozenBrushCache.Get(Color.FromArgb(8, 0, 0, 0)), IsHitTestVisible = false });
                shellGrid.Children.Add(new Rectangle { RadiusX = 19, RadiusY = 19, Margin = new Thickness(-2, 0, -2, -3), Fill = FrozenBrushCache.Get(Color.FromArgb(11, 0, 0, 0)), IsHitTestVisible = false });
                shellGrid.Children.Add(new Rectangle { RadiusX = 18.5, RadiusY = 18.5, Margin = new Thickness(-0.5), Stroke = FrozenBrushCache.Get(oLine), StrokeThickness = 1.0, IsHitTestVisible = false });
                var shelfGlassBody = new Rectangle
                {
                    RadiusX = 18,
                    RadiusY = 18,
                    Fill = new LinearGradientBrush(fTop, fBot, new Point(0, 0), new Point(0, 1)),
                    Stroke = new LinearGradientBrush(sTop, sBot, new Point(0, 0), new Point(0, 1)),
                    StrokeThickness = 1.0,
                    IsHitTestVisible = false
                };
                shellGrid.Children.Add(shelfGlassBody);
                DwmGlass.AttachToElement(shelfGlassBody, 18.0, theme, false);
            }

            _shellChromeWrap = new Border
            {
                CornerRadius = new CornerRadius(18),
                ClipToBounds = true,
                Background = Brushes.Transparent
            };
            _shellChromeWrap.MouseRightButtonUp += (s, e) =>
            {
                if (e.Handled) return;
                e.Handled = true;
                OpenContextMenu(BuildEmptyAreaMenu(), _shellChromeWrap);
            };

            var outerStack = new StackPanel();

            // 1. Sleek Draggable Header Bar (Breadcrumb + Quick Search + Sort + Add/Paste + Collapse + Settings)
            var hdr = new DockPanel
            {
                Margin = new Thickness(14, 11, 10, 6),
                Background = Brushes.Transparent,
                Cursor = Cursors.SizeAll
            };
            if (isFrameless)
            {
                hdr.Opacity = 0.78;
                hdr.MouseEnter += (s, e) => hdr.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(130)));
                hdr.MouseLeave += (s, e) => hdr.BeginAnimation(OpacityProperty, new DoubleAnimation(0.78, TimeSpan.FromMilliseconds(180)));
            }
            hdr.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ChangedButton == MouseButton.Left && !e.Handled)
                    StartDragShelfWindow();
            };

            var hdrBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(hdrBtns, Dock.Right);

            hdrBtns.Children.Add(BuildHeaderIconBtn("\uE721", L10n.T("tip_shelf_filter"), () =>
            {
                _searchVisible = !_searchVisible;
                if (!_searchVisible) _searchQuery = "";
                RebuildShellChrome();
                RenderVisibleItems();
                if (_searchVisible && _searchBox != null)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        Activate();
                        _searchBox.Focus();
                    }), DispatcherPriority.Input);
                }
            }));

            hdrBtns.Children.Add(BuildHeaderIconBtn("\uE8CB", L10n.F("tip_shelf_sort_fmt", GetSortDisplayName(_prefs.ShelfSortBy)), () =>
            {
                var cm = BuildSortMenu();
                OpenContextMenu(cm, hdrBtns);
            }));

            hdrBtns.Children.Add(BuildHeaderIconBtn("\uE710", L10n.T("tip_shelf_add"), () =>
            {
                var cm = BuildQuickAddMenu();
                OpenContextMenu(cm, hdrBtns);
            }));

            hdrBtns.Children.Add(BuildHeaderIconBtn("\uE70E", L10n.T("tip_shelf_collapse"), () =>
            {
                _prefs.ShelfCollapsed = true;
                if (_onPositionChanged != null) _onPositionChanged();
                ApplyPrefs();
            }));

            hdrBtns.Children.Add(BuildHeaderIconBtn("\uE713", L10n.T("tip_shelf_settings"), () =>
            {
                if (_onOpenShelfSettings != null) _onOpenShelfSettings();
            }));

            var leftTitle = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (!IsAtRoot())
            {
                var backBtn = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(7, 2.5, 8, 2.5),
                    Margin = new Thickness(0, 0, 7, 0),
                    Background = _subtleBg,
                    Cursor = Cursors.Hand,
                    Child = new TextBlock { Text = L10n.T("shelf_back"), FontSize = 11.5, FontWeight = FontWeights.Medium, Foreground = _mainBr }
                };
                backBtn.MouseEnter += (s, e) => backBtn.Opacity = 0.78;
                backBtn.MouseLeave += (s, e) => backBtn.Opacity = 1.0;
                backBtn.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                backBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; NavigateUp(); };
                leftTitle.Children.Add(backBtn);
            }
            else
            {
                leftTitle.Children.Add(new TextBlock
                {
                    Text = "\uE8B7",
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 13,
                    Foreground = FrozenBrushCache.Get(_accentColor),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 7, 0)
                });
            }

            string folderTitle = IsAtRoot()
                ? (string.IsNullOrWhiteSpace(_prefs.ShelfCustomPath) ? L10n.T("shelf_title") : System.IO.Path.GetFileName(_currentDir.TrimEnd('\\', '/')))
                : System.IO.Path.GetFileName(_currentDir.TrimEnd('\\', '/'));
            if (string.IsNullOrEmpty(folderTitle)) folderTitle = L10n.T("shelf_title");

            leftTitle.Children.Add(new TextBlock
            {
                Text = folderTitle,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = _mainBr,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 140,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var countLbl = new TextBlock
            {
                Name = "ShelfCountLbl",
                Text = _allItems.Count > 0 ? (" · " + _allItems.Count) : "",
                FontSize = 11,
                Foreground = _subBr,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0.5, 0, 0)
            };
            leftTitle.Children.Add(countLbl);

            hdr.Children.Add(hdrBtns);
            hdr.Children.Add(leftTitle);
            outerStack.Children.Add(hdr);

            // 2. Optional Inline Live Search Bar
            if (_searchVisible)
            {
                var sWrap = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Background = _isDark ? FrozenBrushCache.Get(Color.FromArgb(44, 0, 0, 0)) : FrozenBrushCache.Get(Color.FromArgb(205, 255, 255, 255)),
                    BorderBrush = _cardBorderBr,
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(12, 0, 12, 7),
                    Padding = new Thickness(9, 4.5, 9, 4.5)
                };
                var sg = new Grid();
                var ph = new TextBlock
                {
                    Text = L10n.T("shelf_search_ph"),
                    FontSize = 11.5,
                    Foreground = _subBr,
                    Opacity = 0.75,
                    IsHitTestVisible = false,
                    VerticalAlignment = VerticalAlignment.Center,
                    Visibility = string.IsNullOrEmpty(_searchQuery) ? Visibility.Visible : Visibility.Collapsed
                };
                _searchBox = new TextBox
                {
                    Text = _searchQuery,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    FontSize = 12,
                    Foreground = _mainBr,
                    CaretBrush = _mainBr
                };
                _searchBox.TextChanged += (s, e) =>
                {
                    _searchQuery = _searchBox.Text ?? "";
                    ph.Visibility = string.IsNullOrEmpty(_searchQuery) ? Visibility.Visible : Visibility.Collapsed;
                    RenderVisibleItems();
                };
                sg.Children.Add(ph);
                sg.Children.Add(_searchBox);
                sWrap.Child = sg;
                outerStack.Children.Add(sWrap);
            }
            else
            {
                _searchBox = null;
            }

            // 3. Optional Minimal Category Filter Pills
            if (_prefs.ShelfShowCategoryBar)
            {
                var catBar = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Margin = new Thickness(12, 0, 12, 8)
                };
                var cats = new[]
                {
                    Tuple.Create("all", L10n.T("shelf_cat_all")),
                    Tuple.Create("image", L10n.T("shelf_cat_img")),
                    Tuple.Create("doc", L10n.T("shelf_cat_doc")),
                    Tuple.Create("media", L10n.T("shelf_cat_media")),
                    Tuple.Create("folder", L10n.T("shelf_cat_folder"))
                };
                foreach (var c in cats)
                {
                    string catKey = c.Item1;
                    bool active = (_activeCategory == catKey);
                    var pill = new Border
                    {
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(9, 3, 9, 3),
                        Margin = new Thickness(0, 0, 5, 0),
                        Background = active ? FrozenBrushCache.Get(_accentColor) : _subtleBg,
                        Cursor = Cursors.Hand,
                        Child = new TextBlock
                        {
                            Text = c.Item2,
                            FontSize = 11,
                            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                            Foreground = active ? Brushes.White : _mainBr
                        }
                    };
                    FluentMotion.AttachHoverScale(pill, 1.05, 0.94);
                    pill.MouseEnter += (s, e) => { if (!active) pill.Opacity = 0.82; };
                    pill.MouseLeave += (s, e) => pill.Opacity = 1.0;
                    pill.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                    pill.MouseLeftButtonUp += (s, e) =>
                    {
                        e.Handled = true;
                        _activeCategory = catKey;
                        RebuildShellChrome();
                        RenderVisibleItems(true);
                    };
                    catBar.Children.Add(pill);
                }
                outerStack.Children.Add(catBar);
            }

            // 4. Scrollable Adaptive Card Gallery
            double maxH = Math.Max(200, Math.Min(760, _prefs.ShelfMaxHeight));
            _cardsScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = maxH,
                Margin = new Thickness(10, 0, 10, 10),
                Background = Brushes.Transparent
            };
            _cardsScroll.Resources.Add(typeof(ScrollBar), BuildSlimScrollStyle());

            var scrollBody = new StackPanel();
            _emptyHintText = new TextBlock
            {
                Text = L10n.T("shelf_empty_hint"),
                FontSize = 11.5,
                Foreground = _subBr,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(14, 24, 14, 24),
                Visibility = Visibility.Collapsed
            };
            _cardsPanel = new WrapPanel { Orientation = Orientation.Horizontal, RenderTransform = new TranslateTransform(0, 0) };
            scrollBody.Children.Add(_emptyHintText);
            scrollBody.Children.Add(_cardsPanel);
            _cardsScroll.Content = scrollBody;
            outerStack.Children.Add(_cardsScroll);

            _shellChromeWrap.Child = outerStack;
            shellGrid.Children.Add(_shellChromeWrap);

            // 5. Breathing Drag-In Drop Overlay (appears seamlessly when dragging files from external apps!)
            _dropOverlayText = new TextBlock
            {
                Text = L10n.T("shelf_drop_move"),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var dropPill = new Border
            {
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(16, 8, 16, 8),
                Background = FrozenBrushCache.Get(Color.FromArgb(230, _accentColor.R, _accentColor.G, _accentColor.B)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = _dropOverlayText
            };
            _dropOverlay = new Border
            {
                CornerRadius = new CornerRadius(17),
                Background = FrozenBrushCache.Get(Color.FromArgb(46, _accentColor.R, _accentColor.G, _accentColor.B)),
                BorderBrush = FrozenBrushCache.Get(_accentColor),
                BorderThickness = new Thickness(2),
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
                Child = dropPill
            };
            shellGrid.Children.Add(_dropOverlay);

            _rootHost.Children.Add(shellGrid);
        }

        private void BuildCollapsedCapsule(Color fTop, Color fBot, Color sTop, Color sBot, Color oLine)
        {
            var cap = new Grid { Cursor = Cursors.Hand };
            cap.Children.Add(new Rectangle { RadiusX = 20, RadiusY = 20, Margin = new Thickness(-4, -1, -4, -5), Fill = FrozenBrushCache.Get(Color.FromArgb(9, 0, 0, 0)), IsHitTestVisible = false });
            cap.Children.Add(new Rectangle { RadiusX = 18.5, RadiusY = 18.5, Margin = new Thickness(-0.5), Stroke = FrozenBrushCache.Get(oLine), StrokeThickness = 1.0, IsHitTestVisible = false });
            var capBody = new Rectangle
            {
                RadiusX = 18,
                RadiusY = 18,
                Fill = new LinearGradientBrush(fTop, fBot, new Point(0, 0), new Point(0, 1)),
                Stroke = new LinearGradientBrush(sTop, sBot, new Point(0, 0), new Point(1, 1)),
                StrokeThickness = 1.0,
                IsHitTestVisible = false
            };
            cap.Children.Add(capBody);
            DwmGlass.AttachToElement(capBody, 18.0, _prefs.Theme ?? "light", false);

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 9, 12, 9)
            };
            row.Children.Add(new TextBlock
            {
                Text = "\uE8B7",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 13.5,
                Foreground = FrozenBrushCache.Get(_accentColor),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0)
            });
            row.Children.Add(new TextBlock
            {
                Text = _allItems.Count > 0 ? string.Format("{0} · {1}", L10n.T("shelf_title"), _allItems.Count) : L10n.T("shelf_title"),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = _mainBr,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
            row.Children.Add(new TextBlock
            {
                Text = "\uE70D",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 10.5,
                Foreground = _subBr,
                VerticalAlignment = VerticalAlignment.Center
            });

            var inner = new Border { CornerRadius = new CornerRadius(18), Background = Brushes.Transparent, Child = row };
            Point downPt = new Point();
            bool moved = false;
            inner.MouseLeftButtonDown += (s, e) => { downPt = e.GetPosition(this); moved = false; };
            inner.MouseMove += (s, e) =>
            {
                if (e.LeftButton == MouseButtonState.Pressed && !moved)
                {
                    var cur = e.GetPosition(this);
                    if (Math.Abs(cur.X - downPt.X) > 6 || Math.Abs(cur.Y - downPt.Y) > 6)
                    {
                        moved = true;
                        StartDragShelfWindow();
                    }
                }
            };
            inner.MouseLeftButtonUp += (s, e) =>
            {
                if (!moved)
                {
                    _prefs.ShelfCollapsed = false;
                    if (_onPositionChanged != null) _onPositionChanged();
                    ApplyPrefs();
                }
            };
            inner.MouseRightButtonUp += (s, e) => { e.Handled = true; OpenContextMenu(BuildEmptyAreaMenu(), inner); };

            cap.Children.Add(inner);
            _rootHost.Children.Add(cap);
        }

        private Border BuildHeaderIconBtn(string glyph, string tip, Action onClick)
        {
            var bd = new Border
            {
                Width = 25,
                Height = 25,
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(2, 0, 0, 0),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = glyph,
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 11.5,
                    Foreground = _subBr,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            FluentMotion.AttachHoverScale(bd, 1.10, 0.92);
            bd.MouseEnter += (s, e) => bd.Background = _subtleBg;
            bd.MouseLeave += (s, e) => bd.Background = Brushes.Transparent;
            bd.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            bd.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return bd;
        }

        // =========================================================================
        // REAL-TIME DIRECTORY WATCHER & ASYNC SCANNING
        // =========================================================================
        private void AttachWatcher(string dir)
        {
            StopWatcher();
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            try
            {
                _watcher = new FileSystemWatcher(dir)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
                };
                FileSystemEventHandler onFs = (s, e) => TriggerDebouncedRefresh();
                RenamedEventHandler onRen = (s, e) => TriggerDebouncedRefresh();
                _watcher.Created += onFs;
                _watcher.Deleted += onFs;
                _watcher.Changed += onFs;
                _watcher.Renamed += onRen;
                _watcher.EnableRaisingEvents = true;
            }
            catch { }
        }

        private void StopWatcher()
        {
            if (_watcher != null)
            {
                try { _watcher.EnableRaisingEvents = false; _watcher.Dispose(); } catch { }
                _watcher = null;
            }
        }

        private void TriggerDebouncedRefresh()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _debounceTimer.Stop();
                _debounceTimer.Start();
            }));
        }

        private void RefreshDirectoryAsync(bool skipIfUnchanged = false)
        {
            string dir = _currentDir;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                dir = GetRootDirectory();
                _currentDir = dir;
            }

            bool hideLnk = _prefs.ShelfHideShortcuts && IsAtRoot();
            bool hideStash = _prefs.ShelfHideStashFolder && IsAtRoot();
            bool hideExt = _prefs.ShelfHideExtensions;
            int gen = Interlocked.Increment(ref _scanGen);

            ThreadPool.QueueUserWorkItem(_ =>
            {
                var list = ScanDirectory(dir, hideLnk, hideStash, hideExt);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_scanGen != gen) return;
                    if (skipIfUnchanged && AreItemListsSame(_allItems, list)) return;
                    _allItems = list;
                    if (_prefs.ShelfCollapsed)
                    {
                        RebuildShellChrome();
                    }
                    else
                    {
                        UpdateHeaderCount();
                        RenderVisibleItems();
                    }
                    ApplyPositionClamped();
                }));
            });
        }

        private static bool AreItemListsSame(List<ShelfFileItem> a, List<ShelfFileItem> b)
        {
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (!string.Equals(a[i].FullPath, b[i].FullPath, StringComparison.OrdinalIgnoreCase)) return false;
                if (a[i].LastWriteUtc != b[i].LastWriteUtc || a[i].SizeBytes != b[i].SizeBytes || a[i].SubItemCount != b[i].SubItemCount) return false;
            }
            return true;
        }

        private static List<ShelfFileItem> ScanDirectory(string dir, bool hideShortcuts, bool hideStashFolder, bool hideExtensions)
        {
            var items = new List<ShelfFileItem>();
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return items;

            try
            {
                var di = new DirectoryInfo(dir);
                foreach (var fsi in di.EnumerateFileSystemInfos())
                {
                    try
                    {
                        var attr = fsi.Attributes;
                        if ((attr & FileAttributes.Hidden) != 0 || (attr & FileAttributes.System) != 0) continue;
                        string name = fsi.Name ?? "";
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                        if (name.StartsWith("~$", StringComparison.Ordinal)) continue; // Office live lock files

                        bool isDir = (attr & FileAttributes.Directory) != 0;
                        if (isDir)
                        {
                            if (hideStashFolder && name.Equals("桌面收纳", StringComparison.OrdinalIgnoreCase)) continue;
                            int subCnt = 0;
                            try
                            {
                                foreach (var sub in Directory.EnumerateFileSystemEntries(fsi.FullName))
                                {
                                    subCnt++;
                                    if (subCnt >= 99) break;
                                }
                            }
                            catch { }

                            items.Add(new ShelfFileItem
                            {
                                FullPath = fsi.FullName,
                                Name = name,
                                DisplayName = name,
                                Extension = "",
                                BadgeText = subCnt >= 99 ? "99+" : (subCnt > 0 ? subCnt.ToString() : L10n.T("shelf_empty_badge")),
                                AccentColor = Color.FromRgb(217, 119, 6),
                                IsDirectory = true,
                                SizeBytes = 0,
                                LastWriteUtc = fsi.LastWriteTimeUtc,
                                SubItemCount = subCnt,
                                Category = ShelfFileCategory.Folder
                            });
                        }
                        else
                        {
                            string ext = (fsi.Extension ?? "").ToLowerInvariant();
                            if (_tempIgnoreExts.Contains(ext)) continue;
                            if (hideShortcuts && (ext == ".lnk" || ext == ".url" || ext == ".appref-ms")) continue;

                            var fi = fsi as FileInfo;
                            long size = fi != null ? fi.Length : 0;
                            ShelfFileCategory cat;
                            string badge;
                            Color accent;
                            ClassifyExtension(ext, out cat, out badge, out accent);

                            string disp = (hideExtensions && !string.IsNullOrEmpty(ext))
                                ? System.IO.Path.GetFileNameWithoutExtension(name)
                                : name;
                            if (string.IsNullOrWhiteSpace(disp)) disp = name;

                            items.Add(new ShelfFileItem
                            {
                                FullPath = fsi.FullName,
                                Name = name,
                                DisplayName = disp,
                                Extension = ext,
                                BadgeText = badge,
                                AccentColor = accent,
                                IsDirectory = false,
                                SizeBytes = size,
                                LastWriteUtc = fsi.LastWriteTimeUtc,
                                Category = cat
                            });
                        }
                    }
                    catch { }
                }
            }
            catch { }

            return items;
        }

        private static void ClassifyExtension(string ext, out ShelfFileCategory cat, out string badge, out Color accent)
        {
            string clean = (ext ?? "").TrimStart('.').ToUpperInvariant();
            if (clean.Length > 4) clean = clean.Substring(0, 4);

            if (_imgExts.Contains(ext))
            {
                cat = ShelfFileCategory.Image;
                badge = string.IsNullOrEmpty(clean) ? "IMG" : clean;
                accent = Color.FromRgb(14, 165, 233);
            }
            else if (_vidExts.Contains(ext))
            {
                cat = ShelfFileCategory.Video;
                badge = string.IsNullOrEmpty(clean) ? "VID" : clean;
                accent = Color.FromRgb(139, 92, 246);
            }
            else if (_audExts.Contains(ext))
            {
                cat = ShelfFileCategory.Audio;
                badge = string.IsNullOrEmpty(clean) ? "AUDIO" : clean;
                accent = Color.FromRgb(236, 72, 153);
            }
            else if (_docExts.Contains(ext))
            {
                cat = ShelfFileCategory.Document;
                badge = string.IsNullOrEmpty(clean) ? "DOC" : clean;
                if (ext == ".pdf") accent = Color.FromRgb(220, 38, 38);
                else if (ext == ".doc" || ext == ".docx" || ext == ".wps") accent = Color.FromRgb(37, 99, 235);
                else if (ext == ".xls" || ext == ".xlsx" || ext == ".csv" || ext == ".et") accent = Color.FromRgb(16, 185, 129);
                else if (ext == ".ppt" || ext == ".pptx" || ext == ".dps") accent = Color.FromRgb(234, 88, 12);
                else accent = Color.FromRgb(71, 85, 105);
            }
            else if (_arcExts.Contains(ext))
            {
                cat = ShelfFileCategory.Archive;
                badge = string.IsNullOrEmpty(clean) ? "ZIP" : clean;
                accent = Color.FromRgb(217, 119, 6);
            }
            else if (_codeExts.Contains(ext))
            {
                cat = ShelfFileCategory.Code;
                badge = string.IsNullOrEmpty(clean) ? "CODE" : clean;
                accent = Color.FromRgb(124, 58, 237);
            }
            else if (ext == ".lnk" || ext == ".url")
            {
                cat = ShelfFileCategory.Shortcut;
                badge = "LNK";
                accent = Color.FromRgb(0, 103, 192);
            }
            else
            {
                cat = ShelfFileCategory.Other;
                badge = string.IsNullOrEmpty(clean) ? "FILE" : clean;
                accent = Color.FromRgb(100, 116, 139);
            }
        }

        private void UpdateHeaderCount()
        {
            // Light visual refresh of count label without recreating whole chrome
            if (_shellChromeWrap == null) return;
            var lbl = FindVisualChildByName<TextBlock>(_shellChromeWrap, "ShelfCountLbl");
            if (lbl != null)
                lbl.Text = _allItems.Count > 0 ? (" · " + _allItems.Count) : "";
        }

        private static T FindVisualChildByName<T>(DependencyObject parent, string name) where T : FrameworkElement
        {
            if (parent == null) return null;
            int n = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < n; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                var fe = child as T;
                if (fe != null && fe.Name == name) return fe;
                var hit = FindVisualChildByName<T>(child, name);
                if (hit != null) return hit;
            }
            return null;
        }

        // =========================================================================
        // FILTERING, SORTING & BESPOKE MEDIA-FIRST CARD RENDERING
        // =========================================================================
        private void RenderVisibleItems(bool animateTransition = false)
        {
            if (_cardsPanel == null) return;
            _cardsPanel.Children.Clear();
            _cardByPath.Clear();

            IEnumerable<ShelfFileItem> seq = _allItems;

            if (_activeCategory == "image")
                seq = seq.Where(x => x.Category == ShelfFileCategory.Image);
            else if (_activeCategory == "doc")
                seq = seq.Where(x => x.Category == ShelfFileCategory.Document || x.Category == ShelfFileCategory.Code || x.Category == ShelfFileCategory.Archive);
            else if (_activeCategory == "media")
                seq = seq.Where(x => x.Category == ShelfFileCategory.Audio || x.Category == ShelfFileCategory.Video);
            else if (_activeCategory == "folder")
                seq = seq.Where(x => x.Category == ShelfFileCategory.Folder);

            string q = (_searchQuery ?? "").Trim().ToLowerInvariant();
            if (q.Length > 0)
                seq = seq.Where(x => (x.Name ?? "").ToLowerInvariant().Contains(q) || (x.BadgeText ?? "").ToLowerInvariant().Contains(q));

            string sort = _prefs.ShelfSortBy ?? "recent";
            if (sort == "name")
                seq = seq.OrderBy(x => x.IsDirectory ? 0 : 1).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase);
            else if (sort == "size")
                seq = seq.OrderByDescending(x => x.SizeBytes).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase);
            else if (sort == "type")
                seq = seq.OrderBy(x => (int)x.Category).ThenByDescending(x => x.LastWriteUtc);
            else // "recent"
                seq = seq.OrderByDescending(x => x.LastWriteUtc);

            _visibleItems = seq.ToList();

            if (_visibleItems.Count == 0)
            {
                _emptyHintText.Text = q.Length > 0
                    ? L10n.F("shelf_no_match", _searchQuery.Trim())
                    : (_activeCategory == "all"
                        ? L10n.T("shelf_empty_hint")
                        : L10n.T("shelf_empty_cat"));
                _emptyHintText.Visibility = Visibility.Visible;
                return;
            }

            _emptyHintText.Visibility = Visibility.Collapsed;
            double tileW = Math.Max(68, Math.Min(124, _prefs.ShelfTileSize));
            double tileH = Math.Round(tileW * 1.12);

            for (int i = 0; i < _visibleItems.Count; i++)
            {
                var item = _visibleItems[i];
                var card = BuildFileCard(item, i, tileW, tileH);
                _cardByPath[item.FullPath] = card;
                _cardsPanel.Children.Add(card);
            }
            if (animateTransition)
            {
                var tf = _cardsPanel.RenderTransform as TranslateTransform;
                if (tf != null) FluentMotion.PlaySlideFadeIn(_cardsPanel, tf, 0, 8.0, 175);
            }
        }

        private Border BuildFileCard(ShelfFileItem item, int visIndex, double cardW, double cardH)
        {
            var scale = new ScaleTransform(1.0, 1.0);
            bool isSelected = string.Equals(_selectedPath, item.FullPath, StringComparison.OrdinalIgnoreCase);

            var card = new Border
            {
                Width = cardW,
                Height = cardH,
                Margin = new Thickness(5),
                CornerRadius = new CornerRadius(12),
                Background = _cardIdleBg,
                BorderBrush = isSelected ? FrozenBrushCache.Get(_accentColor) : _cardBorderBr,
                BorderThickness = new Thickness(isSelected ? 1.8 : 1.0),
                Cursor = Cursors.Hand,
                ClipToBounds = true,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = scale,
                Tag = item
            };

            Border hoverCaptionScrim = null;
            Border hoverEyeBtn = null;

            bool pureVisualMedia =
                (item.Category == ShelfFileCategory.Image || item.Category == ShelfFileCategory.Video) &&
                _prefs.ShelfHideImageLabels;

            if (pureVisualMedia)
            {
                // FULL-BLEED PURE GALLERY CARD (Zero text at rest! Smooth frosted caption + QuickLook eye on hover!)
                card.Background = FrozenBrushCache.Get(_isDark ? Color.FromArgb(65, 15, 23, 42) : Color.FromArgb(40, 15, 23, 42));
                var g = new Grid
                {
                    Clip = new RectangleGeometry(new Rect(0, 0, cardW - 2, cardH - 2), 11, 11)
                };

                var img = new Image
                {
                    Stretch = Stretch.UniformToFill,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                g.Children.Add(img);

                // Crisp inner glass frame highlight so even white screenshots have exquisite definition
                g.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(11.5),
                    BorderBrush = FrozenBrushCache.Get(Color.FromArgb(75, 255, 255, 255)),
                    BorderThickness = new Thickness(1),
                    IsHitTestVisible = false
                });

                if (item.Category == ShelfFileCategory.Video)
                {
                    // Sleek circular translucent Play emblem for video files
                    g.Children.Add(new Border
                    {
                        Width = 30,
                        Height = 30,
                        CornerRadius = new CornerRadius(15),
                        Background = FrozenBrushCache.Get(Color.FromArgb(165, 15, 23, 42)),
                        BorderBrush = FrozenBrushCache.Get(Color.FromArgb(130, 255, 255, 255)),
                        BorderThickness = new Thickness(1),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        IsHitTestVisible = false,
                        Child = new TextBlock
                        {
                            Text = "\uE768",
                            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                            FontSize = 11,
                            Foreground = Brushes.White,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(2, 0, 0, 0)
                        }
                    });
                }

                // Hover-only subtle bottom caption veil (100% invisible at rest!)
                hoverCaptionScrim = new Border
                {
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Padding = new Thickness(6, 10, 6, 5),
                    Opacity = 0.0,
                    IsHitTestVisible = false,
                    Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(195, 8, 12, 22), new Point(0, 0), new Point(0, 1)),
                    Child = new TextBlock
                    {
                        Text = item.DisplayName,
                        FontSize = 10.5,
                        FontWeight = FontWeights.Medium,
                        Foreground = Brushes.White,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        HorizontalAlignment = HorizontalAlignment.Center
                    }
                };
                g.Children.Add(hoverCaptionScrim);

                // Hover-only tiny QuickLook eye badge in top-right (1-click instant full-screen preview!)
                hoverEyeBtn = new Border
                {
                    Width = 22,
                    Height = 22,
                    CornerRadius = new CornerRadius(11),
                    Margin = new Thickness(0, 5, 5, 0),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Background = FrozenBrushCache.Get(Color.FromArgb(168, 15, 23, 42)),
                    BorderBrush = FrozenBrushCache.Get(Color.FromArgb(85, 255, 255, 255)),
                    BorderThickness = new Thickness(0.8),
                    Opacity = 0.0,
                    Cursor = Cursors.Hand,
                    Child = new TextBlock
                    {
                        Text = "\uE890",
                        FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                        FontSize = 10.5,
                        Foreground = Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                hoverEyeBtn.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                hoverEyeBtn.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    OpenQuickLook(visIndex);
                };
                g.Children.Add(hoverEyeBtn);

                card.Child = g;

                DesktopThumbLoader.RequestThumbnailAsync(item, 280, bmp =>
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (bmp != null)
                        {
                            img.Opacity = 0;
                            img.Source = bmp;
                            img.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                        }
                    }));
                });
            }
            else if (item.Category == ShelfFileCategory.Audio)
            {
                // ELEGANT MUSIC / AUDIO CARD (Embedded Cover OR Bespoke Vinyl Disc + Readable Track Title!)
                var rootGrid = new Grid
                {
                    Clip = new RectangleGeometry(new Rect(0, 0, cardW - 2, cardH - 2), 11, 11)
                };
                rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Math.Max(30, cardH * 0.34)) });

                var artStage = new Border
                {
                    Margin = new Thickness(6, 6, 6, 2),
                    CornerRadius = new CornerRadius(9),
                    ClipToBounds = true,
                    Background = new LinearGradientBrush(
                        Color.FromRgb(49, 46, 129),
                        Color.FromRgb(15, 23, 42),
                        new Point(0, 0), new Point(1, 1))
                };
                var artGrid = new Grid
                {
                    Clip = new RectangleGeometry(new Rect(0, 0, Math.Max(20, cardW - 14), Math.Max(20, cardH * 0.66 - 10)), 8.5, 8.5)
                };

                // Default vinyl artwork (gracefully covered if audio file has embedded album cover!)
                var vinylRing = new Ellipse
                {
                    Width = Math.Max(30, cardW * 0.44),
                    Height = Math.Max(30, cardW * 0.44),
                    Fill = FrozenBrushCache.Get(Color.FromArgb(90, 255, 255, 255)),
                    Stroke = FrozenBrushCache.Get(Color.FromArgb(110, 255, 255, 255)),
                    StrokeThickness = 1.2,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var noteGlyph = new TextBlock
                {
                    Text = "\uE8D6",
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = Math.Max(15, cardW * 0.21),
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var coverImg = new Image { Stretch = Stretch.UniformToFill };
                RenderOptions.SetBitmapScalingMode(coverImg, BitmapScalingMode.HighQuality);

                var fmtBadge = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(4, 1, 4, 1),
                    Margin = new Thickness(0, 4, 4, 0),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Background = FrozenBrushCache.Get(Color.FromArgb(165, 15, 23, 42)),
                    Child = new TextBlock { Text = item.BadgeText, FontSize = 8.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White }
                };

                artGrid.Children.Add(vinylRing);
                artGrid.Children.Add(noteGlyph);
                artGrid.Children.Add(coverImg);
                artGrid.Children.Add(fmtBadge);
                artStage.Child = artGrid;
                Grid.SetRow(artStage, 0);
                rootGrid.Children.Add(artStage);

                var lbl = new TextBlock
                {
                    Text = item.DisplayName,
                    FontSize = 10.8,
                    FontWeight = FontWeights.Medium,
                    Foreground = _mainBr,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxHeight = 29,
                    LineHeight = 13.5,
                    Margin = new Thickness(6, 2, 6, 4),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetRow(lbl, 1);
                rootGrid.Children.Add(lbl);

                card.Child = rootGrid;

                DesktopThumbLoader.RequestThumbnailAsync(item, 220, bmp =>
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (bmp != null) coverImg.Source = bmp;
                    }));
                });
            }
            else
            {
                // ELEGANT DOCUMENT / FOLDER / ARCHIVE / CODE / LABELED-IMAGE CARD
                // Soft type-colored top wash + crisp system icon + refined corner type pill + 2-line clear label!
                Color ac = item.AccentColor;
                var topWash = new LinearGradientBrush(
                    Color.FromArgb((byte)(_isDark ? 42 : 24), ac.R, ac.G, ac.B),
                    Color.FromArgb(0, ac.R, ac.G, ac.B),
                    new Point(0, 0), new Point(0, 0.72));

                var rootGrid = new Grid
                {
                    Background = topWash,
                    Clip = new RectangleGeometry(new Rect(0, 0, cardW - 2, cardH - 2), 11, 11)
                };
                rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Math.Max(31, cardH * 0.36)) });

                var icoZone = new Grid();
                double icoSz = Math.Max(32, Math.Min(48, cardW * 0.46));
                var icoImg = new Image
                {
                    Width = icoSz,
                    Height = icoSz,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 6, 0, 0)
                };
                RenderOptions.SetBitmapScalingMode(icoImg, BitmapScalingMode.HighQuality);
                icoZone.Children.Add(icoImg);

                // Delicate format / folder-count badge in top-right corner
                if (!string.IsNullOrEmpty(item.BadgeText))
                {
                    icoZone.Children.Add(new Border
                    {
                        CornerRadius = new CornerRadius(4.5),
                        Padding = new Thickness(4.5, 1, 4.5, 1),
                        Margin = new Thickness(0, 5, 5, 0),
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Top,
                        Background = FrozenBrushCache.Get(Color.FromArgb((byte)(_isDark ? 65 : 28), ac.R, ac.G, ac.B)),
                        Child = new TextBlock
                        {
                            Text = item.BadgeText,
                            FontSize = 8.5,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = FrozenBrushCache.Get(_isDark
                                ? Color.FromRgb((byte)Math.Min(255, ac.R + 75), (byte)Math.Min(255, ac.G + 75), (byte)Math.Min(255, ac.B + 75))
                                : ac)
                        }
                    });
                }

                Grid.SetRow(icoZone, 0);
                rootGrid.Children.Add(icoZone);

                var lbl = new TextBlock
                {
                    Text = item.DisplayName,
                    FontSize = 10.8,
                    FontWeight = FontWeights.Medium,
                    Foreground = _mainBr,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxHeight = 29,
                    LineHeight = 13.5,
                    Margin = new Thickness(6, 1, 6, 5),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetRow(lbl, 1);
                rootGrid.Children.Add(lbl);

                card.Child = rootGrid;

                DesktopThumbLoader.RequestThumbnailAsync(item, (item.Category == ShelfFileCategory.Image || item.Category == ShelfFileCategory.Video) ? 200 : 128, bmp =>
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (bmp != null)
                        {
                            if (item.Category == ShelfFileCategory.Image || item.Category == ShelfFileCategory.Video)
                            {
                                icoImg.Width = cardW - 14;
                                icoImg.Height = Math.Max(36, cardH * 0.56);
                                icoImg.Stretch = Stretch.UniformToFill;
                                icoImg.Clip = new RectangleGeometry(new Rect(0, 0, icoImg.Width, icoImg.Height), 7, 7);
                            }
                            icoImg.Source = bmp;
                        }
                    }));
                });
            }

            // Smooth GPU hover interactions
            card.MouseEnter += (s, e) =>
            {
                _hoveredPath = item.FullPath;
                if (!pureVisualMedia) card.Background = _cardHoverBg;
                var up = new DoubleAnimation(1.045, TimeSpan.FromMilliseconds(125)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, up);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, up);
                if (hoverCaptionScrim != null)
                    hoverCaptionScrim.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(130)));
                if (hoverEyeBtn != null)
                    hoverEyeBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(0.95, TimeSpan.FromMilliseconds(130)));
            };
            card.MouseLeave += (s, e) =>
            {
                if (string.Equals(_hoveredPath, item.FullPath, StringComparison.OrdinalIgnoreCase)) _hoveredPath = null;
                if (!pureVisualMedia) card.Background = _cardIdleBg;
                var dn = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, dn);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, dn);
                if (hoverCaptionScrim != null)
                    hoverCaptionScrim.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(150)));
                if (hoverEyeBtn != null)
                    hoverEyeBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(150)));
            };

            // Single-Click Open (or Double-Click if configured) + Drag-Out (zero accidental opens!) + Middle-Click QuickLook
            card.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                SelectItem(item.FullPath);
                _dragStartPt = e.GetPosition(this);
                _dragItemPath = item.FullPath;
                _dragArmed = true;
                _dragLaunched = false;
            };
            card.MouseMove += (s, e) =>
            {
                if (!_dragArmed || e.LeftButton != MouseButtonState.Pressed || string.IsNullOrEmpty(_dragItemPath)) return;
                Point cur = e.GetPosition(this);
                if (Math.Abs(cur.X - _dragStartPt.X) >= SystemParameters.MinimumHorizontalDragDistance ||
                    Math.Abs(cur.Y - _dragStartPt.Y) >= SystemParameters.MinimumVerticalDragDistance)
                {
                    _dragArmed = false;
                    _dragLaunched = true;
                    string dragPath = _dragItemPath;
                    _isInternalDrag = true;
                    try
                    {
                        var data = new DataObject(DataFormats.FileDrop, new[] { dragPath });
                        DragDrop.DoDragDrop(card, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
                    }
                    catch { }
                    finally
                    {
                        _isInternalDrag = false;
                        HideDropOverlay();
                        TriggerDebouncedRefresh();
                    }
                }
            };
            card.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                bool wasDrag = _dragLaunched || !_dragArmed;
                _dragArmed = false;
                _dragLaunched = false;
                if (wasDrag) return;

                // Ctrl+Click selects without opening (for keyboard F2/Delete/Space workflow!)
                if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) return;

                if (_prefs.ShelfSingleClickOpen)
                {
                    if (item.IsDirectory) NavigateInto(item.FullPath);
                    else LaunchFileSafe(item.FullPath);
                    return;
                }

                var now = DateTime.UtcNow;
                bool isDouble = string.Equals(_lastClickPath, item.FullPath, StringComparison.OrdinalIgnoreCase) &&
                                (now - _lastClickUtc).TotalMilliseconds <= 420;
                _lastClickPath = item.FullPath;
                _lastClickUtc = now;

                if (isDouble)
                {
                    _lastClickPath = "";
                    if (item.IsDirectory) NavigateInto(item.FullPath);
                    else LaunchFileSafe(item.FullPath);
                }
            };
            card.MouseDown += (s, e) =>
            {
                if (e.ChangedButton == MouseButton.Middle)
                {
                    e.Handled = true;
                    SelectItem(item.FullPath);
                    OpenQuickLook(visIndex);
                }
            };
            card.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                SelectItem(item.FullPath);
                OpenContextMenu(BuildItemContextMenu(item, visIndex), card);
            };

            // Folder cards act as direct drop targets (drag any file onto a folder card to move inside!)
            if (item.IsDirectory)
            {
                card.AllowDrop = true;
                card.DragEnter += (s, e) =>
                {
                    if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    {
                        bool copyEff = ShouldUseCopyDropEffect(e.Data, item.FullPath);
                        e.Effects = copyEff ? DragDropEffects.Copy : DragDropEffects.Move;
                        card.BorderBrush = FrozenBrushCache.Get(_accentColor);
                        card.BorderThickness = new Thickness(2.2);
                        var up = new DoubleAnimation(1.07, TimeSpan.FromMilliseconds(110));
                        scale.BeginAnimation(ScaleTransform.ScaleXProperty, up);
                        scale.BeginAnimation(ScaleTransform.ScaleYProperty, up);
                        HideDropOverlay();
                        e.Handled = true;
                    }
                };
                card.DragOver += (s, e) =>
                {
                    if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    {
                        bool copyEff = ShouldUseCopyDropEffect(e.Data, item.FullPath);
                        e.Effects = copyEff ? DragDropEffects.Copy : DragDropEffects.Move;
                        HideDropOverlay();
                        e.Handled = true;
                    }
                };
                card.DragLeave += (s, e) =>
                {
                    bool sel = string.Equals(_selectedPath, item.FullPath, StringComparison.OrdinalIgnoreCase);
                    card.BorderBrush = sel ? FrozenBrushCache.Get(_accentColor) : _cardBorderBr;
                    card.BorderThickness = new Thickness(sel ? 1.8 : 1.0);
                    var dn = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120));
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, dn);
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, dn);
                    e.Handled = true;
                };
                card.Drop += (s, e) =>
                {
                    e.Handled = true;
                    card.BorderBrush = _cardBorderBr;
                    card.BorderThickness = new Thickness(1.0);
                    var dn = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120));
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, dn);
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, dn);
                    HideDropOverlay();

                    var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                    bool copyMode = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
                    if (files != null && files.Length > 0)
                        TransferFilesIntoDirectoryAsync(files, item.FullPath, copyMode);
                };
            }

            return card;
        }

        private void SelectItem(string fullPath)
        {
            _selectedPath = fullPath;
            foreach (var kv in _cardByPath)
            {
                bool sel = string.Equals(kv.Key, fullPath, StringComparison.OrdinalIgnoreCase);
                kv.Value.BorderBrush = sel ? FrozenBrushCache.Get(_accentColor) : _cardBorderBr;
                kv.Value.BorderThickness = new Thickness(sel ? 1.8 : 1.0);
            }
        }

        // =========================================================================
        // FOLDER NAVIGATION, QUICKLOOK & KEYBOARD SHORTCUTS
        // =========================================================================
        private void NavigateInto(string folderPath)
        {
            if (string.IsNullOrEmpty(folderPath) || !Directory.Exists(folderPath)) return;
            _currentDir = folderPath;
            _activeCategory = "all";
            _searchQuery = "";
            _selectedPath = null;
            AttachWatcher(_currentDir);
            RebuildShellChrome();
            RefreshDirectoryAsync();
        }

        private void NavigateUp()
        {
            if (IsAtRoot()) return;
            try
            {
                var parent = Directory.GetParent(_currentDir);
                string root = GetRootDirectory();
                if (parent != null && parent.FullName.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    _currentDir = parent.FullName;
                else
                    _currentDir = root;
            }
            catch { _currentDir = GetRootDirectory(); }
            _activeCategory = "all";
            _searchQuery = "";
            _selectedPath = null;
            AttachWatcher(_currentDir);
            RebuildShellChrome();
            RefreshDirectoryAsync();
        }

        private void OpenQuickLook(int visIndex)
        {
            if (_visibleItems == null || _visibleItems.Count == 0) return;
            var ql = new QuickLookWindow(new List<ShelfFileItem>(_visibleItems), visIndex, _isDark, NavigateInto);
            ql.Show();
        }

        private void OnShelfKeyDown(object sender, KeyEventArgs e)
        {
            if (_searchBox != null && _searchBox.IsKeyboardFocused)
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    _searchVisible = false;
                    _searchQuery = "";
                    RebuildShellChrome();
                    RenderVisibleItems();
                }
                return;
            }

            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (ctrl && e.Key == Key.V)
            {
                e.Handled = true;
                PasteFromClipboard();
                return;
            }

            string activeTarget = !string.IsNullOrEmpty(_hoveredPath) ? _hoveredPath : _selectedPath;
            int selIdx = -1;
            if (!string.IsNullOrEmpty(activeTarget))
                selIdx = _visibleItems.FindIndex(x => string.Equals(x.FullPath, activeTarget, StringComparison.OrdinalIgnoreCase));

            if (e.Key == Key.Back && !IsAtRoot())
            {
                e.Handled = true;
                NavigateUp();
            }
            else if (e.Key == Key.Space && selIdx >= 0)
            {
                e.Handled = true;
                OpenQuickLook(selIdx);
            }
            else if (e.Key == Key.Enter && selIdx >= 0)
            {
                e.Handled = true;
                var it = _visibleItems[selIdx];
                if (it.IsDirectory) NavigateInto(it.FullPath);
                else LaunchFileSafe(it.FullPath);
            }
            else if (e.Key == Key.F2 && selIdx >= 0)
            {
                e.Handled = true;
                PromptRenameItem(_visibleItems[selIdx]);
            }
            else if (e.Key == Key.Delete && selIdx >= 0)
            {
                e.Handled = true;
                DeleteItemToRecycleBin(_visibleItems[selIdx]);
            }
            else if (ctrl && e.Key == Key.C && selIdx >= 0)
            {
                e.Handled = true;
                CopyFileToClipboard(_visibleItems[selIdx].FullPath);
            }
            else if (e.Key == Key.F5)
            {
                e.Handled = true;
                RefreshDirectoryAsync();
            }
        }

        // =========================================================================
        // DRAG-IN, COPY/MOVE SAFETY, CLIPBOARD IMAGE PASTE, RENAME & RECYCLE BIN
        // =========================================================================
        private static bool ShouldUseCopyDropEffect(IDataObject data, string targetDir)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) return true;
            try
            {
                var files = data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length > 0 && !string.IsNullOrEmpty(files[0]) && !string.IsNullOrEmpty(targetDir))
                {
                    string srcRoot = System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(files[0]));
                    string dstRoot = System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(targetDir));
                    if (!string.Equals(srcRoot, dstRoot, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch { }
            return false;
        }

        private void OnShelfDragEnterOrOver(object sender, DragEventArgs e)
        {
            if (_isInternalDrag)
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                bool copy = ShouldUseCopyDropEffect(e.Data, _currentDir);
                e.Effects = copy ? DragDropEffects.Copy : DragDropEffects.Move;
                if (_dropOverlay != null)
                {
                    _dropOverlayText.Text = copy ? L10n.T("shelf_drop_copy") : L10n.T("shelf_drop_move");
                    _dropOverlay.Visibility = Visibility.Visible;
                }
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        }

        private void OnShelfDragLeave(object sender, DragEventArgs e)
        {
            HideDropOverlay();
        }

        private void OnShelfDrop(object sender, DragEventArgs e)
        {
            HideDropOverlay();
            if (_isInternalDrag) { e.Handled = true; return; }
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                bool copy = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
                if (files != null && files.Length > 0)
                    TransferFilesIntoDirectoryAsync(files, _currentDir, copy);
            }
            e.Handled = true;
        }

        private void HideDropOverlay()
        {
            if (_dropOverlay != null) _dropOverlay.Visibility = Visibility.Collapsed;
        }

        private void TransferFilesIntoDirectoryAsync(string[] sources, string targetDir, bool forceCopy)
        {
            if (sources == null || sources.Length == 0 || string.IsNullOrEmpty(targetDir) || !Directory.Exists(targetDir)) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string normTarget = System.IO.Path.GetFullPath(targetDir).TrimEnd('\\');
                int okCount = 0;
                int failCount = 0;
                int skippedCount = 0;
                string firstError = null;
                foreach (var src in sources)
                {
                    if (string.IsNullOrEmpty(src)) continue;
                    try
                    {
                        string normSrc = System.IO.Path.GetFullPath(src).TrimEnd('\\');
                        string srcParent = (System.IO.Path.GetDirectoryName(normSrc) ?? "").TrimEnd('\\');
                        // Never drop a file onto its own current folder or a folder into itself!
                        if (!forceCopy && string.Equals(srcParent, normTarget, StringComparison.OrdinalIgnoreCase)) continue;
                        if (string.Equals(normSrc, normTarget, StringComparison.OrdinalIgnoreCase)) continue;
                        if (Directory.Exists(normSrc) && normTarget.StartsWith(normSrc + "\\", StringComparison.OrdinalIgnoreCase)) continue;

                        string name = System.IO.Path.GetFileName(normSrc);
                        string dst = MakeUniquePath(targetDir, name);
                        bool sameDrive = string.Equals(System.IO.Path.GetPathRoot(normSrc), System.IO.Path.GetPathRoot(dst), StringComparison.OrdinalIgnoreCase);

                        if (Directory.Exists(normSrc))
                        {
                            if (!forceCopy && sameDrive)
                            {
                                Directory.Move(normSrc, dst);
                                okCount++;
                            }
                            else
                            {
                                int beforeSkip = skippedCount;
                                bool copiedRoot = CopyDirectoryRecursive(normSrc, dst, 0, ref skippedCount);
                                if (copiedRoot) okCount++;
                                else if (skippedCount == beforeSkip) skippedCount++;
                            }
                        }
                        else if (File.Exists(normSrc))
                        {
                            if (!forceCopy && sameDrive)
                            {
                                File.Move(normSrc, dst);
                                okCount++;
                            }
                            else if ((File.GetAttributes(normSrc) & FileAttributes.ReparsePoint) != 0)
                            {
                                skippedCount++;
                            }
                            else
                            {
                                File.Copy(normSrc, dst, false);
                                okCount++;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        failCount++;
                        if (firstError == null) firstError = System.IO.Path.GetFileName(src) + ": " + ex.Message;
                        DiagLog.Error("Shelf.Transfer", src, ex);
                    }
                }
                TriggerDebouncedRefresh();
                if (failCount > 0 || skippedCount > 0)
                {
                    int capOk = okCount;
                    int capFail = failCount;
                    int capSkip = skippedCount;
                    string capErr = firstError ?? "";
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        string msg = capFail > 0
                            ? L10n.F("shelf_xfer_partial", capOk, capFail, capSkip, capErr)
                            : L10n.F("shelf_xfer_skipped", capOk, capSkip);
                        MessageBox.Show(msg, L10n.T("shelf_title"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    }));
                }
            });
        }

        private static bool CopyDirectoryRecursive(string srcDir, string dstDir, int depth, ref int skippedCount)
        {
            if (depth > 32) throw new IOException("Directory nesting depth limit exceeded.");
            FileAttributes dirAttrs = File.GetAttributes(srcDir);
            if ((dirAttrs & FileAttributes.ReparsePoint) != 0)
            {
                skippedCount++;
                return false;
            }
            Directory.CreateDirectory(dstDir);
            foreach (var f in Directory.GetFiles(srcDir))
            {
                if ((File.GetAttributes(f) & FileAttributes.ReparsePoint) != 0)
                {
                    skippedCount++;
                    continue;
                }
                File.Copy(f, System.IO.Path.Combine(dstDir, System.IO.Path.GetFileName(f)), false);
            }
            foreach (var d in Directory.GetDirectories(srcDir))
                CopyDirectoryRecursive(d, System.IO.Path.Combine(dstDir, System.IO.Path.GetFileName(d)), depth + 1, ref skippedCount);
            return true;
        }

        private static string MakeUniquePath(string dir, string fileName)
        {
            string full = System.IO.Path.Combine(dir, fileName);
            if (!File.Exists(full) && !Directory.Exists(full)) return full;
            string stem = System.IO.Path.GetFileNameWithoutExtension(fileName);
            string ext = System.IO.Path.GetExtension(fileName);
            for (int n = 2; n < 9999; n++)
            {
                string cand = System.IO.Path.Combine(dir, string.Format("{0} ({1}){2}", stem, n, ext));
                if (!File.Exists(cand) && !Directory.Exists(cand)) return cand;
            }
            return System.IO.Path.Combine(dir, stem + "_" + DateTime.Now.Ticks + ext);
        }

        private void PasteFromClipboard()
        {
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    var list = Clipboard.GetFileDropList();
                    if (list != null && list.Count > 0)
                    {
                        var arr = new string[list.Count];
                        list.CopyTo(arr, 0);
                        TransferFilesIntoDirectoryAsync(arr, _currentDir, true);
                        return;
                    }
                }
                if (Clipboard.ContainsImage())
                {
                    var img = Clipboard.GetImage();
                    if (img != null)
                    {
                        string fileName = string.Format("{0}_{1:yyyyMMdd_HHmmss}.png", L10n.T("shelf_shot_prefix"), DateTime.Now);
                        string dst = MakeUniquePath(_currentDir, fileName);
                        var enc = new PngBitmapEncoder();
                        enc.Frames.Add(BitmapFrame.Create(img));
                        using (var fs = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None))
                            enc.Save(fs);
                        TriggerDebouncedRefresh();
                        return;
                    }
                }
            }
            catch { }
        }

        private void PasteClipboardTextAsNote()
        {
            try
            {
                if (!Clipboard.ContainsText()) return;
                string txt = Clipboard.GetText();
                if (string.IsNullOrWhiteSpace(txt)) return;
                string fileName = string.Format("{0}_{1:yyyyMMdd_HHmmss}.txt", L10n.T("shelf_note_prefix"), DateTime.Now);
                string dst = MakeUniquePath(_currentDir, fileName);
                File.WriteAllText(dst, txt, Encoding.UTF8);
                TriggerDebouncedRefresh();
            }
            catch { }
        }

        private void PromptNewFolder()
        {
            string defName = L10n.T("dlg_def_folder");
            var dlg = new ShelfInputDialog(L10n.T("dlg_new_folder"), defName, defName.Length, _isDark, name => ValidateFileName(name, null));
            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.ResultText))
            {
                try
                {
                    Directory.CreateDirectory(MakeUniquePath(_currentDir, dlg.ResultText));
                    TriggerDebouncedRefresh();
                }
                catch { }
            }
        }

        private void PromptNewTextFile()
        {
            string defNote = L10n.T("dlg_def_note");
            int selLen = System.IO.Path.GetFileNameWithoutExtension(defNote).Length;
            var dlg = new ShelfInputDialog(L10n.T("dlg_new_note"), defNote, selLen, _isDark, name => ValidateFileName(name, null));
            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.ResultText))
            {
                try
                {
                    string dst = MakeUniquePath(_currentDir, dlg.ResultText);
                    File.WriteAllText(dst, "", Encoding.UTF8);
                    TriggerDebouncedRefresh();
                }
                catch { }
            }
        }

        private void PromptRenameItem(ShelfFileItem item)
        {
            if (item == null) return;
            int selLen = item.IsDirectory ? item.Name.Length : System.IO.Path.GetFileNameWithoutExtension(item.Name).Length;
            var dlg = new ShelfInputDialog(L10n.T("dlg_rename"), item.Name, selLen, _isDark, name => ValidateFileName(name, item.FullPath));
            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.ResultText) && !string.Equals(dlg.ResultText, item.Name, StringComparison.Ordinal))
            {
                string parent = System.IO.Path.GetDirectoryName(item.FullPath);
                if (string.IsNullOrEmpty(parent)) return;
                string dst = System.IO.Path.Combine(parent, dlg.ResultText);
                try
                {
                    if (item.IsDirectory) Directory.Move(item.FullPath, dst);
                    else File.Move(item.FullPath, dst);
                    _selectedPath = dst;
                    TriggerDebouncedRefresh();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(L10n.F("val_rename_fail", ex.Message), L10n.T("shelf_title"), MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }

        private string ValidateFileName(string name, string existingFullPath)
        {
            if (string.IsNullOrWhiteSpace(name)) return L10n.T("val_empty");
            char[] invalid = System.IO.Path.GetInvalidFileNameChars();
            for (int i = 0; i < invalid.Length; i++)
                if (name.IndexOf(invalid[i]) >= 0) return L10n.T("val_invalid");
            if (name == "." || name == "..") return L10n.T("val_empty");
            string target = System.IO.Path.Combine(_currentDir, name);
            if (!string.Equals(target, existingFullPath, StringComparison.OrdinalIgnoreCase) &&
                (File.Exists(target) || Directory.Exists(target)))
                return L10n.T("val_exists");
            return null;
        }

        private void DeleteItemToRecycleBin(ShelfFileItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.FullPath)) return;
            string p = item.FullPath;
            string name = item.DisplayName;
            if (string.Equals(_selectedPath, p, StringComparison.OrdinalIgnoreCase)) _selectedPath = null;
            Native.SendFilesToRecycleBinAsync(new[] { p }, (ok, err) =>
            {
                TriggerDebouncedRefresh();
                if (!ok)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        MessageBox.Show(
                            L10n.F("shelf_del_fail", name, err ?? "aborted"),
                            L10n.T("shelf_title"),
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }));
                }
            });
        }

        private static void CopyFileToClipboard(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                var sc = new StringCollection();
                sc.Add(path);
                Clipboard.SetFileDropList(sc);
            }
            catch { }
        }

        // =========================================================================
        // FROSTED CONTEXT MENUS
        // =========================================================================
        private ContextMenu BuildItemContextMenu(ShelfFileItem item, int visIndex)
        {
            var cm = new ContextMenu { Resources = _menuRes };

            var mQuick = new MenuItem { Header = L10n.T("shelf_m_quick") };
            mQuick.Click += (s, e) => OpenQuickLook(visIndex);
            cm.Items.Add(mQuick);

            if (item.IsDirectory)
            {
                var mOpenIn = new MenuItem { Header = L10n.T("shelf_m_open_in") };
                mOpenIn.Click += (s, e) => NavigateInto(item.FullPath);
                cm.Items.Add(mOpenIn);

                var mOpenExp = new MenuItem { Header = L10n.T("shelf_m_open_exp") };
                mOpenExp.Click += (s, e) => LaunchFileSafe(item.FullPath);
                cm.Items.Add(mOpenExp);
            }
            else
            {
                var mOpen = new MenuItem { Header = L10n.T("shelf_m_open") };
                mOpen.Click += (s, e) => LaunchFileSafe(item.FullPath);
                cm.Items.Add(mOpen);
            }

            cm.Items.Add(new Separator());

            var mCopyFile = new MenuItem { Header = L10n.T("shelf_m_copy_file") };
            mCopyFile.Click += (s, e) => CopyFileToClipboard(item.FullPath);
            cm.Items.Add(mCopyFile);

            if (item.Category == ShelfFileCategory.Image)
            {
                var mCopyImg = new MenuItem { Header = L10n.T("shelf_m_copy_img") };
                mCopyImg.Click += (s, e) =>
                {
                    var bmp = DesktopThumbLoader.LoadImageNoLock(item.FullPath, 0);
                    if (bmp != null) { try { Clipboard.SetImage(bmp); } catch { } }
                };
                cm.Items.Add(mCopyImg);
            }

            var mCopyPath = new MenuItem { Header = L10n.T("shelf_m_copy_path") };
            mCopyPath.Click += (s, e) => { try { Clipboard.SetText(item.FullPath); } catch { } };
            cm.Items.Add(mCopyPath);

            var mReveal = new MenuItem { Header = L10n.T("shelf_m_reveal") };
            mReveal.Click += (s, e) => RevealInExplorer(item.FullPath);
            cm.Items.Add(mReveal);

            cm.Items.Add(new Separator());

            var mRename = new MenuItem { Header = L10n.T("shelf_m_rename") };
            mRename.Click += (s, e) => PromptRenameItem(item);
            cm.Items.Add(mRename);

            var mDel = new MenuItem { Header = L10n.T("shelf_m_del") };
            mDel.Click += (s, e) => DeleteItemToRecycleBin(item);
            cm.Items.Add(mDel);

            return cm;
        }

        private ContextMenu BuildQuickAddMenu()
        {
            var cm = new ContextMenu { Resources = _menuRes };

            bool hasFiles = false, hasImg = false, hasTxt = false;
            try
            {
                hasFiles = Clipboard.ContainsFileDropList();
                hasImg = Clipboard.ContainsImage();
                hasTxt = Clipboard.ContainsText();
            }
            catch { }

            if (hasImg)
            {
                var mPasteImg = new MenuItem { Header = L10n.T("shelf_m_paste_img") };
                mPasteImg.Click += (s, e) => PasteFromClipboard();
                cm.Items.Add(mPasteImg);
            }
            if (hasFiles)
            {
                var mPasteFiles = new MenuItem { Header = L10n.T("shelf_m_paste_file") };
                mPasteFiles.Click += (s, e) => PasteFromClipboard();
                cm.Items.Add(mPasteFiles);
            }
            if (hasTxt && !hasFiles && !hasImg)
            {
                var mPasteTxt = new MenuItem { Header = L10n.T("shelf_m_paste_txt") };
                mPasteTxt.Click += (s, e) => PasteClipboardTextAsNote();
                cm.Items.Add(mPasteTxt);
            }
            if (cm.Items.Count > 0) cm.Items.Add(new Separator());

            var mNewDir = new MenuItem { Header = L10n.T("dlg_new_folder") };
            mNewDir.Click += (s, e) => PromptNewFolder();
            cm.Items.Add(mNewDir);

            var mNewTxt = new MenuItem { Header = L10n.T("shelf_m_new_txt_ext") };
            mNewTxt.Click += (s, e) => PromptNewTextFile();
            cm.Items.Add(mNewTxt);

            cm.Items.Add(new Separator());

            var mOpenDir = new MenuItem { Header = L10n.T("shelf_m_open_dir") };
            mOpenDir.Click += (s, e) => LaunchFileSafe(_currentDir);
            cm.Items.Add(mOpenDir);

            return cm;
        }

        private ContextMenu BuildSortMenu()
        {
            var cm = new ContextMenu { Resources = _menuRes };
            var opts = new[]
            {
                Tuple.Create("recent", L10n.T("sort_recent")),
                Tuple.Create("type", L10n.T("sort_type")),
                Tuple.Create("name", L10n.T("sort_name")),
                Tuple.Create("size", L10n.T("sort_size"))
            };
            foreach (var o in opts)
            {
                string key = o.Item1;
                var mi = new MenuItem
                {
                    Header = ((_prefs.ShelfSortBy == key) ? "✓  " : "    ") + o.Item2
                };
                mi.Click += (s, e) =>
                {
                    _prefs.ShelfSortBy = key;
                    if (_onPositionChanged != null) _onPositionChanged();
                    RenderVisibleItems();
                };
                cm.Items.Add(mi);
            }
            return cm;
        }

        private ContextMenu BuildEmptyAreaMenu()
        {
            var cm = new ContextMenu { Resources = _menuRes };

            var mPaste = new MenuItem { Header = L10n.T("shelf_m_paste") };
            mPaste.Click += (s, e) => PasteFromClipboard();
            cm.Items.Add(mPaste);

            var mNewDir = new MenuItem { Header = L10n.T("dlg_new_folder") };
            mNewDir.Click += (s, e) => PromptNewFolder();
            cm.Items.Add(mNewDir);

            var mNewTxt = new MenuItem { Header = L10n.T("dlg_new_note") };
            mNewTxt.Click += (s, e) => PromptNewTextFile();
            cm.Items.Add(mNewTxt);

            cm.Items.Add(new Separator());

            var mPureImg = new MenuItem { Header = (_prefs.ShelfHideImageLabels ? "✓  " : "    ") + L10n.T("shelf_m_pure_img") };
            mPureImg.Click += (s, e) =>
            {
                _prefs.ShelfHideImageLabels = !_prefs.ShelfHideImageLabels;
                if (_onPositionChanged != null) _onPositionChanged();
                RenderVisibleItems();
            };
            cm.Items.Add(mPureImg);

            var mHideLnk = new MenuItem { Header = (_prefs.ShelfHideShortcuts ? "✓  " : "    ") + L10n.T("shelf_m_hide_lnk") };
            mHideLnk.Click += (s, e) =>
            {
                _prefs.ShelfHideShortcuts = !_prefs.ShelfHideShortcuts;
                if (_onPositionChanged != null) _onPositionChanged();
                RefreshDirectoryAsync();
            };
            cm.Items.Add(mHideLnk);

            var mCollapse = new MenuItem { Header = _prefs.ShelfCollapsed ? L10n.T("shelf_m_expand") : L10n.T("shelf_m_collapse") };
            mCollapse.Click += (s, e) =>
            {
                _prefs.ShelfCollapsed = !_prefs.ShelfCollapsed;
                if (_onPositionChanged != null) _onPositionChanged();
                ApplyPrefs();
            };
            cm.Items.Add(mCollapse);

            cm.Items.Add(new Separator());

            var mRefresh = new MenuItem { Header = L10n.T("shelf_m_refresh") };
            mRefresh.Click += (s, e) => RefreshDirectoryAsync();
            cm.Items.Add(mRefresh);

            var mExp = new MenuItem { Header = L10n.T("shelf_m_open_desk") };
            mExp.Click += (s, e) => LaunchFileSafe(_currentDir);
            cm.Items.Add(mExp);

            var mReset = new MenuItem { Header = L10n.T("shelf_m_reset_pos") };
            mReset.Click += (s, e) =>
            {
                _prefs.ShelfX = -1;
                _prefs.ShelfY = 44;
                if (_onPositionChanged != null) _onPositionChanged();
                ApplyPositionClamped();
            };
            cm.Items.Add(mReset);

            var mSet = new MenuItem { Header = L10n.T("shelf_m_settings") };
            mSet.Click += (s, e) => { if (_onOpenShelfSettings != null) _onOpenShelfSettings(); };
            cm.Items.Add(mSet);

            return cm;
        }

        private static void OpenContextMenu(ContextMenu cm, UIElement target)
        {
            if (cm == null) return;
            cm.PlacementTarget = target;
            cm.Placement = PlacementMode.MousePoint;
            cm.IsOpen = true;
        }

        // =========================================================================
        // SHARED STATIC HELPERS
        // =========================================================================
        private static string GetSortDisplayName(string sort)
        {
            if (sort == "type") return L10n.T("sort_type");
            if (sort == "name") return L10n.T("sort_name");
            if (sort == "size") return L10n.T("sort_size");
            return L10n.T("sort_recent");
        }

        public static bool IsTextPreviewable(string ext)
        {
            return !string.IsNullOrEmpty(ext) && _textPreviewExts.Contains(ext);
        }

        public static string FormatFileSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return string.Format("{0:0.#} KB", bytes / 1024.0);
            if (bytes < 1024L * 1024L * 1024L) return string.Format("{0:0.##} MB", bytes / (1024.0 * 1024.0));
            return string.Format("{0:0.##} GB", bytes / (1024.0 * 1024.0 * 1024.0));
        }

        public static void LaunchFileSafe(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                Native.AllowSetForegroundWindow(-1);
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch { }
        }

        public static void RevealInExplorer(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                Native.AllowSetForegroundWindow(-1);
                Process.Start("explorer.exe", "/select,\"" + path + "\"");
            }
            catch { }
        }

        private static Style BuildSlimScrollStyle()
        {
            string xaml =
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>" +
                "<Setter Property='Width' Value='5'/><Setter Property='MinWidth' Value='5'/><Setter Property='Background' Value='Transparent'/>" +
                "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>" +
                "<Track Name='PART_Track' IsDirectionReversed='True'><Track.Thumb><Thumb><Thumb.Template>" +
                "<ControlTemplate TargetType='Thumb'><Border CornerRadius='2.5' Background='#4564748B'/></ControlTemplate>" +
                "</Thumb.Template></Thumb></Track.Thumb></Track></ControlTemplate></Setter.Value></Setter></Style>";
            return (Style)XamlReader.Parse(xaml);
        }
    }
}
