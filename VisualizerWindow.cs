using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace LucDockApp
{
    // =========================================================================
    // ALBUM ART DOMINANT COLOR PALETTE EXTRACTOR (HSV Vibrancy Weighted)
    // =========================================================================
    internal static class AlbumPaletteExtractor
    {
        public static void Extract(BitmapSource src, out Color primary, out Color secondary)
        {
            primary = Color.FromRgb(56, 189, 248);
            secondary = Color.FromRgb(45, 212, 191);
            if (src == null) return;

            try
            {
                // Downsample cleanly to 36x36 Bgra32 for fast (<1ms) dominant hue clustering
                double sx = 36.0 / Math.Max(1, src.PixelWidth);
                double sy = 36.0 / Math.Max(1, src.PixelHeight);
                var scaled = new TransformedBitmap(src, new ScaleTransform(sx, sy));
                var conv = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
                int w = conv.PixelWidth;
                int h = conv.PixelHeight;
                int stride = w * 4;
                byte[] px = new byte[stride * h];
                conv.CopyPixels(px, stride, 0);

                // 24 hue buckets (15 deg each) weighted by saturation & luminance vibrancy
                double[] bucketScore = new double[24];
                double[] sumR = new double[24];
                double[] sumG = new double[24];
                double[] sumB = new double[24];
                double[] sumW = new double[24];

                double fallbackR = 0, fallbackG = 0, fallbackB = 0, fallbackCnt = 0;

                for (int i = 0; i < px.Length; i += 4)
                {
                    byte b = px[i], g = px[i + 1], r = px[i + 2], a = px[i + 3];
                    if (a < 180) continue;

                    double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
                    double max = Math.Max(rf, Math.Max(gf, bf));
                    double min = Math.Min(rf, Math.Min(gf, bf));
                    double d = max - min;
                    double v = max;
                    double s = (max > 0.001) ? (d / max) : 0.0;

                    fallbackR += r; fallbackG += g; fallbackB += b; fallbackCnt++;

                    // Skip muddy darks, near-whites, and dull grays
                    if (v < 0.20 || (s < 0.16 && v > 0.82) || s < 0.14) continue;

                    double hue = 0;
                    if (d > 0.0001)
                    {
                        if (max == rf) hue = 60.0 * (((gf - bf) / d) % 6.0);
                        else if (max == gf) hue = 60.0 * (((bf - rf) / d) + 2.0);
                        else hue = 60.0 * (((rf - gf) / d) + 4.0);
                        if (hue < 0) hue += 360.0;
                    }

                    int bi = ((int)(hue / 15.0)) % 24;
                    double weight = Math.Pow(s, 1.55) * (0.35 + 0.65 * Math.Sin(v * Math.PI * 0.85));
                    bucketScore[bi] += weight;
                    sumR[bi] += r * weight;
                    sumG[bi] += g * weight;
                    sumB[bi] += b * weight;
                    sumW[bi] += weight;
                }

                int best1 = -1;
                double max1 = 0;
                for (int i = 0; i < 24; i++)
                {
                    if (bucketScore[i] > max1) { max1 = bucketScore[i]; best1 = i; }
                }

                if (best1 >= 0 && sumW[best1] > 0.01)
                {
                    primary = BoostForGlass(
                        (byte)(sumR[best1] / sumW[best1]),
                        (byte)(sumG[best1] / sumW[best1]),
                        (byte)(sumB[best1] / sumW[best1]));

                    // Pick secondary distinct hue (>= 45 deg away) if strong enough, else harmonious analogous sibling
                    int best2 = -1;
                    double max2 = max1 * 0.18;
                    for (int i = 0; i < 24; i++)
                    {
                        int dist = Math.Min(Math.Abs(i - best1), 24 - Math.Abs(i - best1));
                        if (dist >= 3 && bucketScore[i] > max2) { max2 = bucketScore[i]; best2 = i; }
                    }

                    if (best2 >= 0 && sumW[best2] > 0.01)
                    {
                        secondary = BoostForGlass(
                            (byte)(sumR[best2] / sumW[best2]),
                            (byte)(sumG[best2] / sumW[best2]),
                            (byte)(sumB[best2] / sumW[best2]));
                    }
                    else
                    {
                        secondary = ShiftHarmonious(primary);
                    }
                }
                else if (fallbackCnt > 0)
                {
                    primary = BoostForGlass((byte)(fallbackR / fallbackCnt), (byte)(fallbackG / fallbackCnt), (byte)(fallbackB / fallbackCnt));
                    secondary = ShiftHarmonious(primary);
                }
            }
            catch { }
        }

        private static Color BoostForGlass(byte r, byte g, byte b)
        {
            // Keep rich album hue while guaranteeing crisp luminosity against dark ocean wave wallpaper
            double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
            double max = Math.Max(rf, Math.Max(gf, bf));
            double min = Math.Min(rf, Math.Min(gf, bf));
            double l = (max + min) * 0.5;

            if (l < 0.54)
            {
                double lift = (0.58 - l) * 0.82;
                rf = Math.Min(1.0, rf + lift);
                gf = Math.Min(1.0, gf + lift);
                bf = Math.Min(1.0, bf + lift);
            }
            // Slight saturation vibrancy boost
            double avg = (rf + gf + bf) / 3.0;
            rf = Math.Max(0.0, Math.Min(1.0, avg + (rf - avg) * 1.18));
            gf = Math.Max(0.0, Math.Min(1.0, avg + (gf - avg) * 1.18));
            bf = Math.Max(0.0, Math.Min(1.0, avg + (bf - avg) * 1.18));
            return Color.FromRgb((byte)(rf * 255), (byte)(gf * 255), (byte)(bf * 255));
        }

        private static Color ShiftHarmonious(Color c)
        {
            // Gentle luminous sibling shift for silk gradient depth
            byte r = (byte)Math.Min(255, c.R * 0.84 + 58);
            byte g = (byte)Math.Min(255, c.G * 0.90 + 48);
            byte b = (byte)Math.Min(255, c.B * 0.96 + 44);
            return Color.FromRgb(r, g, b);
        }
    }

    // =========================================================================
    // NATIVE WASAPI LOOPBACK + 1024-PT FFT + BARK-BAND BEAT DSP ENGINE
    // =========================================================================
    internal sealed class WasapiSpectrumEngine : IDisposable
    {
        public const int FftSize = 1024;
        public const int HalfBands = 18; // Mirrored symmetrically -> 36 crisp visual bars

        private const int AUDCLNT_SHAREMODE_SHARED = 0;
        private const int AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
        private const int AUDCLNT_BUFFERFLAGS_SILENT = 0x2;

        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            [PreserveSig] int Initialize(int shareMode, int streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
            [PreserveSig] int GetBufferSize(out uint numBufferFrames);
            [PreserveSig] int GetStreamLatency(out long hnsLatency);
            [PreserveSig] int GetCurrentPadding(out uint numPaddingFrames);
            [PreserveSig] int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
            [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
            [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr eventHandle);
            [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        }

        [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
            [PreserveSig] int ReleaseBuffer(uint numFramesRead);
            [PreserveSig] int GetNextPacketSize(out uint pNumFramesInNextPacket);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        private static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new Guid("00000003-0000-0010-8000-00aa00389b71");
        private static readonly Guid KSDATAFORMAT_SUBTYPE_PCM = new Guid("00000001-0000-0010-8000-00aa00389b71");

        private readonly float[] _ring = new float[FftSize * 4];
        private int _ringWrite;
        private readonly object _ringLock = new object();

        private readonly double[] _hann = new double[FftSize];
        private readonly double[] _re = new double[FftSize];
        private readonly double[] _im = new double[FftSize];
        private readonly double[] _bandRaw = new double[HalfBands];
        private readonly double[] _bandAgc = new double[HalfBands];
        private readonly double[] _bandSmooth = new double[HalfBands];

        private double _bassAvg = 0.05;
        private double _beatPulse = 0.0;
        private double _sampleRate = 48000.0;
        private volatile bool _running;
        private volatile bool _hasAudioEnergy;
        private long _lastAudioTicks;
        private Thread _captureThread;

        public double BeatIntensity { get { return _beatPulse; } }
        public bool IsAudioActive { get { return _hasAudioEnergy && (Stopwatch.GetTimestamp() - Interlocked.Read(ref _lastAudioTicks)) < Stopwatch.Frequency * 1.6; } }

        public WasapiSpectrumEngine()
        {
            for (int i = 0; i < FftSize; i++)
                _hann[i] = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (FftSize - 1)));
            for (int i = 0; i < HalfBands; i++)
                _bandAgc[i] = 0.12;
        }

        public void Start()
        {
            if (_running) return;
            _running = true;
            _captureThread = new Thread(CaptureLoop) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
            _captureThread.SetApartmentState(ApartmentState.MTA);
            _captureThread.Start();
        }

        public void Stop()
        {
            _running = false;
        }

        public void Dispose()
        {
            Stop();
        }

        private static void ReleaseComSafe(object comObj)
        {
            if (comObj != null && Marshal.IsComObject(comObj))
            {
                try { Marshal.ReleaseComObject(comObj); } catch { }
            }
        }

        private void CaptureLoop()
        {
            bool loggedInitErr = false;
            while (_running)
            {
                ICoreAudioDevice device = null;
                IAudioClient client = null;
                IAudioCaptureClient capture = null;
                IntPtr pFmt = IntPtr.Zero;
                string activeDevId = "";
                try
                {
                    if (!CoreAudioShared.TryGetBestActiveRenderDevice(out device, out activeDevId, true) || device == null)
                    {
                        Thread.Sleep(900);
                        continue;
                    }

                    Guid iidClient = typeof(IAudioClient).GUID;
                    object objClient;
                    int hrAct = device.Activate(ref iidClient, 23, IntPtr.Zero, out objClient);
                    if (hrAct != 0)
                    {
                        if (!loggedInitErr) { loggedInitErr = true; DiagLog.Warn("Visualizer.Activate", "hr=0x" + hrAct.ToString("X")); }
                        Thread.Sleep(900);
                        continue;
                    }
                    client = objClient as IAudioClient;
                    if (client == null || client.GetMixFormat(out pFmt) != 0 || pFmt == IntPtr.Zero)
                    {
                        Thread.Sleep(900);
                        continue;
                    }

                    var wf = (WAVEFORMATEX)Marshal.PtrToStructure(pFmt, typeof(WAVEFORMATEX));
                    _sampleRate = wf.nSamplesPerSec > 8000 ? wf.nSamplesPerSec : 48000.0;
                    int channels = Math.Max(1, (int)wf.nChannels);
                    int bits = wf.wBitsPerSample;
                    bool isFloat = (wf.wFormatTag == 3);
                    if (wf.wFormatTag == 0xFFFE) // WAVE_FORMAT_EXTENSIBLE: inspect exact SubFormat GUID!
                    {
                        if (wf.cbSize >= 22)
                        {
                            byte[] gBytes = new byte[16];
                            Marshal.Copy(new IntPtr(pFmt.ToInt64() + 24), gBytes, 0, 16);
                            Guid subFmt = new Guid(gBytes);
                            if (subFmt == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT) isFloat = true;
                            else if (subFmt == KSDATAFORMAT_SUBTYPE_PCM) isFloat = false;
                            else isFloat = (bits == 32);
                        }
                        else
                        {
                            isFloat = (bits == 32);
                        }
                    }

                    // Try hnsBufferDuration = 0 first (Windows 10/11 recommended shared-loopback auto period), then 40ms/100ms!
                    int hrInit = client.Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK, 0, 0, pFmt, IntPtr.Zero);
                    if (hrInit != 0)
                        hrInit = client.Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK, 400000, 0, pFmt, IntPtr.Zero);
                    if (hrInit != 0)
                        hrInit = client.Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK, 1000000, 0, pFmt, IntPtr.Zero);
                    if (hrInit != 0)
                    {
                        if (!loggedInitErr) { loggedInitErr = true; DiagLog.Warn("Visualizer.Init", "hr=0x" + hrInit.ToString("X")); }
                        Thread.Sleep(900);
                        continue;
                    }

                    Guid iidCap = typeof(IAudioCaptureClient).GUID;
                    object objCap;
                    if (client.GetService(ref iidCap, out objCap) != 0)
                    {
                        Thread.Sleep(900);
                        continue;
                    }
                    capture = objCap as IAudioCaptureClient;
                    if (capture == null || client.Start() != 0)
                    {
                        Thread.Sleep(900);
                        continue;
                    }
                    loggedInitErr = false;

                    float[] tmpFloat = new float[8192];
                    short[] tmpPcm16 = new short[8192];
                    int[] tmpPcm32 = new int[8192];
                    byte[] tmpBytes = new byte[24576];
                    long lastEndpointCheckTicks = Stopwatch.GetTimestamp();

                    while (_running)
                    {
                        uint packetFrames = 0;
                        int hrNext = capture.GetNextPacketSize(out packetFrames);
                        if (hrNext != 0) break; // Device changed -> reconnect cleanly

                        if (packetFrames == 0)
                        {
                            // While silent on current endpoint, check every 1.6s whether another output device (headphones/HDMI/Win10 default switch) became active!
                            long nowT = Stopwatch.GetTimestamp();
                            if (!IsAudioActive && (nowT - lastEndpointCheckTicks) > Stopwatch.Frequency * 1.6)
                            {
                                lastEndpointCheckTicks = nowT;
                                ICoreAudioDevice probeDev = null;
                                string probeId = "";
                                if (CoreAudioShared.TryGetBestActiveRenderDevice(out probeDev, out probeId, true))
                                {
                                    ReleaseComSafe(probeDev);
                                    if (!string.IsNullOrEmpty(probeId) && !string.Equals(probeId, activeDevId, StringComparison.OrdinalIgnoreCase))
                                        break; // Hot-switch immediately to the active audio endpoint!
                                }
                            }
                            Thread.Sleep(IsAudioActive ? 8 : 40);
                            continue;
                        }

                        while (packetFrames > 0 && _running)
                        {
                            IntPtr pData;
                            uint numFrames, flags;
                            ulong devPos, qpcPos;
                            if (capture.GetBuffer(out pData, out numFrames, out flags, out devPos, out qpcPos) != 0)
                                break;

                            try
                            {
                                bool silent = (flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0 || pData == IntPtr.Zero;
                                int totalSamples = (int)numFrames * channels;
                                double energySum = 0;

                                lock (_ringLock)
                                {
                                    if (silent)
                                    {
                                        for (int f = 0; f < numFrames; f++)
                                        {
                                            _ring[_ringWrite] = 0f;
                                            _ringWrite = (_ringWrite + 1) % _ring.Length;
                                        }
                                    }
                                    else if (isFloat && bits == 32 && totalSamples > 0)
                                    {
                                        if (tmpFloat.Length < totalSamples) tmpFloat = new float[totalSamples];
                                        Marshal.Copy(pData, tmpFloat, 0, totalSamples);
                                        for (int f = 0; f < numFrames; f++)
                                        {
                                            int baseIdx = f * channels;
                                            float mono = channels >= 2
                                                ? (tmpFloat[baseIdx] + tmpFloat[baseIdx + 1]) * 0.5f
                                                : tmpFloat[baseIdx];
                                            _ring[_ringWrite] = mono;
                                            _ringWrite = (_ringWrite + 1) % _ring.Length;
                                            energySum += mono * mono;
                                        }
                                    }
                                    else if (!isFloat && bits == 32 && totalSamples > 0)
                                    {
                                        if (tmpPcm32.Length < totalSamples) tmpPcm32 = new int[totalSamples];
                                        Marshal.Copy(pData, tmpPcm32, 0, totalSamples);
                                        for (int f = 0; f < numFrames; f++)
                                        {
                                            int baseIdx = f * channels;
                                            float mono = (channels >= 2
                                                ? ((tmpPcm32[baseIdx] / 2147483648f) + (tmpPcm32[baseIdx + 1] / 2147483648f)) * 0.5f
                                                : (tmpPcm32[baseIdx] / 2147483648f));
                                            _ring[_ringWrite] = mono;
                                            _ringWrite = (_ringWrite + 1) % _ring.Length;
                                            energySum += mono * mono;
                                        }
                                    }
                                    else if (bits == 24 && totalSamples > 0)
                                    {
                                        int byteLen = totalSamples * 3;
                                        if (tmpBytes.Length < byteLen) tmpBytes = new byte[byteLen];
                                        Marshal.Copy(pData, tmpBytes, 0, byteLen);
                                        for (int f = 0; f < numFrames; f++)
                                        {
                                            int b0 = f * channels * 3;
                                            int s0 = (tmpBytes[b0] | (tmpBytes[b0 + 1] << 8) | ((sbyte)tmpBytes[b0 + 2] << 16));
                                            float mono = s0 / 8388608f;
                                            if (channels >= 2)
                                            {
                                                int b1 = b0 + 3;
                                                int s1 = (tmpBytes[b1] | (tmpBytes[b1 + 1] << 8) | ((sbyte)tmpBytes[b1 + 2] << 16));
                                                mono = (mono + s1 / 8388608f) * 0.5f;
                                            }
                                            _ring[_ringWrite] = mono;
                                            _ringWrite = (_ringWrite + 1) % _ring.Length;
                                            energySum += mono * mono;
                                        }
                                    }
                                    else if (bits == 16 && totalSamples > 0)
                                    {
                                        if (tmpPcm16.Length < totalSamples) tmpPcm16 = new short[totalSamples];
                                        Marshal.Copy(pData, tmpPcm16, 0, totalSamples);
                                        for (int f = 0; f < numFrames; f++)
                                        {
                                            int baseIdx = f * channels;
                                            float mono = (channels >= 2
                                                ? (tmpPcm16[baseIdx] + tmpPcm16[baseIdx + 1]) * 0.5f
                                                : tmpPcm16[baseIdx]) / 32768f;
                                            _ring[_ringWrite] = mono;
                                            _ringWrite = (_ringWrite + 1) % _ring.Length;
                                            energySum += mono * mono;
                                        }
                                    }
                                }

                                if (numFrames > 0)
                                {
                                    double rms = Math.Sqrt(energySum / numFrames);
                                    if (rms > 0.00045)
                                    {
                                        _hasAudioEnergy = true;
                                        Interlocked.Exchange(ref _lastAudioTicks, Stopwatch.GetTimestamp());
                                    }
                                    else if (!IsAudioActive)
                                    {
                                        // Even if current endpoint emits silent zero packets (Win10 USB/HDMI standby!),
                                        // check every 1.6s if another endpoint actually has live music playing!
                                        long nowT = Stopwatch.GetTimestamp();
                                        if ((nowT - lastEndpointCheckTicks) > Stopwatch.Frequency * 1.6)
                                        {
                                            lastEndpointCheckTicks = nowT;
                                            ICoreAudioDevice probeDev = null;
                                            string probeId = "";
                                            if (CoreAudioShared.TryGetBestActiveRenderDevice(out probeDev, out probeId, true))
                                            {
                                                ReleaseComSafe(probeDev);
                                                if (!string.IsNullOrEmpty(probeId) && !string.Equals(probeId, activeDevId, StringComparison.OrdinalIgnoreCase))
                                                {
                                                    packetFrames = 0;
                                                    break;
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                            finally
                            {
                                capture.ReleaseBuffer(numFrames);
                            }

                            if (packetFrames == 0) { activeDevId = "__switch__"; break; }
                            if (capture.GetNextPacketSize(out packetFrames) != 0) break;
                        }
                        if (activeDevId == "__switch__") break;
                    }
                }
                catch (Exception ex)
                {
                    if (!loggedInitErr) { loggedInitErr = true; DiagLog.Error("Visualizer.CaptureLoop", ex); }
                    Thread.Sleep(800);
                }
                finally
                {
                    if (pFmt != IntPtr.Zero) Marshal.FreeCoTaskMem(pFmt);
                    if (client != null) { try { client.Stop(); } catch { } }
                    ReleaseComSafe(capture);
                    ReleaseComSafe(client);
                    ReleaseComSafe(device);
                }
            }
        }

        // Compute 18 psychoacoustic log-spaced bars (0 = center bass, 17 = outer treble)
        public void ComputeBands(double[] outHalfBands, double dt)
        {
            if (outHalfBands == null || outHalfBands.Length < HalfBands) return;

            lock (_ringLock)
            {
                int start = (_ringWrite - FftSize + _ring.Length) % _ring.Length;
                for (int i = 0; i < FftSize; i++)
                {
                    _re[i] = _ring[(start + i) % _ring.Length] * _hann[i];
                    _im[i] = 0.0;
                }
            }

            // In-place Cooley-Tukey Radix-2 FFT
            RunFft(_re, _im);

            double binHz = _sampleRate / FftSize;
            int maxBin = FftSize / 2 - 1;
            double minFreq = 48.0;
            double maxFreq = Math.Min(13500.0, _sampleRate * 0.42);
            double logRatio = Math.Log(maxFreq / minFreq);

            double bassNow = 0;
            int bassCount = 0;

            for (int b = 0; b < HalfBands; b++)
            {
                double f0 = minFreq * Math.Exp(logRatio * b / HalfBands);
                double f1 = minFreq * Math.Exp(logRatio * (b + 1) / HalfBands);
                int k0 = Math.Max(1, (int)Math.Floor(f0 / binHz));
                int k1 = Math.Max(k0, Math.Min(maxBin, (int)Math.Ceiling(f1 / binHz)));

                double sumMag = 0;
                double peakMag = 0;
                for (int k = k0; k <= k1; k++)
                {
                    double m = Math.Sqrt(_re[k] * _re[k] + _im[k] * _im[k]) / (FftSize * 0.25);
                    sumMag += m;
                    if (m > peakMag) peakMag = m;
                }
                double avgMag = sumMag / Math.Max(1, k1 - k0 + 1);
                // Blend peak + RMS for crisp musical articulation + gentle high-frequency perceptual tilt
                double tilt = 1.0 + b * 0.14;
                double raw = (peakMag * 0.58 + avgMag * 0.42) * tilt;
                // Gentle log-compression so soft melody & loud drums both stay expressive
                double compressed = Math.Log(1.0 + raw * 18.0) / Math.Log(19.0);
                _bandRaw[b] = compressed;

                if (b <= 3) { bassNow += compressed; bassCount++; }
            }

            // Onset / beat transient detection on sub-bass & kick bands (48–220 Hz)
            double bassLevel = bassCount > 0 ? (bassNow / bassCount) : 0;
            double flux = Math.Max(0.0, bassLevel - _bassAvg * 1.12);
            _bassAvg += (bassLevel - _bassAvg) * Math.Min(1.0, dt * 6.5);
            double targetBeat = Math.Min(1.0, flux * 3.8);
            _beatPulse = targetBeat > _beatPulse
                ? _beatPulse + (targetBeat - _beatPulse) * Math.Min(1.0, dt * 38.0)
                : _beatPulse * Math.Exp(-dt * 9.5);

            // Adaptive per-band AGC + asymmetric spring ballistics (fast attack, liquid decay!)
            double decayMul = Math.Exp(-dt * 0.35);
            double upAlpha = 1.0 - Math.Exp(-dt * 34.0);
            double dnAlpha = 1.0 - Math.Exp(-dt * 10.5);

            for (int b = 0; b < HalfBands; b++)
            {
                double val = _bandRaw[b];
                // Track gentle rolling peak so 20% volume and 80% volume both dance cleanly
                _bandAgc[b] = Math.Max(0.065, Math.Max(val, _bandAgc[b] * decayMul));
                double norm = Math.Min(1.0, val / (_bandAgc[b] * 1.08));
                // Subtle center-weighted beat lift + organic arch taper at outer edges
                double arch = 1.0 - 0.24 * Math.Pow((double)b / (HalfBands - 1), 1.6);
                double beatBoost = (b < 6) ? (_beatPulse * 0.22 * (1.0 - b / 6.0)) : 0.0;
                double target = Math.Max(0.0, Math.Min(1.0, Math.Pow(norm, 1.18) * arch + beatBoost));

                double alpha = (target > _bandSmooth[b]) ? upAlpha : dnAlpha;
                _bandSmooth[b] += (target - _bandSmooth[b]) * alpha;
            }

            // 3-tap spatial smoothing for liquid undulating ribbon feel
            for (int b = 0; b < HalfBands; b++)
            {
                double prev = _bandSmooth[Math.Max(0, b - 1)];
                double cur = _bandSmooth[b];
                double next = _bandSmooth[Math.Min(HalfBands - 1, b + 1)];
                outHalfBands[b] = prev * 0.18 + cur * 0.64 + next * 0.18;
            }
        }

        private static void RunFft(double[] re, double[] im)
        {
            int n = re.Length;
            int j = 0;
            for (int i = 1; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j)
                {
                    double tr = re[i]; re[i] = re[j]; re[j] = tr;
                    double ti = im[i]; im[i] = im[j]; im[j] = ti;
                }
            }
            for (int len = 2; len <= n; len <<= 1)
            {
                double ang = -2.0 * Math.PI / len;
                double wlenRe = Math.Cos(ang);
                double wlenIm = Math.Sin(ang);
                for (int i = 0; i < n; i += len)
                {
                    double wRe = 1.0, wIm = 0.0;
                    int half = len >> 1;
                    for (int k = 0; k < half; k++)
                    {
                        int u = i + k;
                        int v = u + half;
                        double vRe = re[v] * wRe - im[v] * wIm;
                        double vIm = re[v] * wIm + im[v] * wRe;
                        re[v] = re[u] - vRe;
                        im[v] = im[u] - vIm;
                        re[u] += vRe;
                        im[u] += vIm;
                        double nwRe = wRe * wlenRe - wIm * wlenIm;
                        wIm = wRe * wlenIm + wIm * wlenRe;
                        wRe = nwRe;
                    }
                }
            }
        }
    }

    // =========================================================================
    // FLOATING CENTERED ALBUM-COLORED MUSIC VISUALIZER (Above Bottom Dock!)
    // =========================================================================
    public class VisualizerWindow : Window
    {
        private const int HalfCount = WasapiSpectrumEngine.HalfBands;
        private const int TotalBars = HalfCount * 2; // 36 ultra-crisp symmetrical bars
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

        private sealed class SpectrumVisualHost : FrameworkElement
        {
            private readonly DrawingVisual _visual = new DrawingVisual();

            public SpectrumVisualHost()
            {
                IsHitTestVisible = false;
                AddVisualChild(_visual);
                AddLogicalChild(_visual);
            }

            protected override int VisualChildrenCount { get { return 1; } }

            protected override Visual GetVisualChild(int index)
            {
                if (index != 0) throw new ArgumentOutOfRangeException("index");
                return _visual;
            }

            public void RenderBars(int count, double[] xs, double[] heights, double[] ys, SolidColorBrush[] brushes, double barW)
            {
                double r = barW * 0.5;
                using (DrawingContext dc = _visual.RenderOpen())
                {
                    for (int i = 0; i < count; i++)
                    {
                        dc.DrawRoundedRectangle(brushes[i], null, new Rect(xs[i], ys[i], barW, heights[i]), r, r);
                    }
                }
            }

            public void Clear()
            {
                using (DrawingContext dc = _visual.RenderOpen()) { }
            }
        }

        private readonly DockPrefs _prefs;
        private readonly WasapiSpectrumEngine _dsp;
        private readonly Canvas _barCanvas;
        private readonly SpectrumVisualHost _barHost;
        private readonly SolidColorBrush[] _barBrushes = new SolidColorBrush[TotalBars];
        private readonly double[] _barX = new double[TotalBars];
        private readonly double[] _lastBarH = new double[TotalBars];
        private readonly double[] _lastBarY = new double[TotalBars];
        private readonly Color[] _lastBarColors = new Color[TotalBars];
        private double _barWidth = 3.6;
        private Color _lastWaveColA;
        private Color _lastWaveColB;
        private readonly Polyline _waveLine;
        private readonly Polyline _waveGlow;
        private readonly PointCollection _wavePoints = new PointCollection(TotalBars);
        private readonly LinearGradientBrush _waveGrad;
        private readonly Border _hoverPill;
        private readonly TextBlock _hoverTrackText;
        private readonly DispatcherTimer _mediaPollTimer;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastFrameSec;
        private bool _rendering;

        private readonly double[] _halfBands = new double[HalfCount];
        private Color _curColorA = Color.FromRgb(56, 189, 248);
        private Color _curColorB = Color.FromRgb(45, 212, 191);
        private Color _targetColorA = Color.FromRgb(56, 189, 248);
        private Color _targetColorB = Color.FromRgb(45, 212, 191);
        private string _lastArtKey = "";
        private string _activeAppId = "";
        private bool _mediaPlaying;
        private bool _hiddenByScene;
        private double _curOpacity = 0.0;
        private bool _isClickThrough = true;
        private IntPtr _hwnd = IntPtr.Zero;
        private int _pollInFlight;
        private int _idlePollSkip;

        public VisualizerWindow(DockPrefs prefs)
        {
            _prefs = prefs;
            _dsp = new WasapiSpectrumEngine();

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = false;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            Width = 340;
            Height = 76;
            FontFamily = L10n.UiFont;

            var root = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Hand };

            // 36 ultra-clean rounded pill bars (centered horizontally)
            _barCanvas = new Canvas { Width = 310, Height = 52, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 18), IsHitTestVisible = false };

            _barWidth = 3.6;
            double gap = 4.6;
            double totalW = TotalBars * _barWidth + (TotalBars - 1) * gap;
            double startX = (310.0 - totalW) * 0.5;

            for (int i = 0; i < TotalBars; i++)
            {
                _barBrushes[i] = new SolidColorBrush(Color.FromRgb(56, 189, 248));
                _barX[i] = startX + i * (_barWidth + gap);
                _lastBarH[i] = 3.6;
                _lastBarY[i] = 24.0;
                _lastBarColors[i] = Color.FromRgb(56, 189, 248);
            }
            _barHost = new SpectrumVisualHost { Width = 310, Height = 52 };
            _barCanvas.Children.Add(_barHost);

            // Optional silk wave mode polylines (pre-allocated zero-GC gradient & points!)
            _waveGrad = new LinearGradientBrush(_curColorB, _curColorA, new Point(0, 0), new Point(0.5, 0)) { SpreadMethod = GradientSpreadMethod.Reflect };
            for (int i = 0; i < TotalBars; i++) _wavePoints.Add(new Point(0, 0));
            _waveGlow = new Polyline
            {
                StrokeThickness = 5.5,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Stroke = _waveGrad,
                Points = _wavePoints,
                Opacity = 0.22,
                Visibility = Visibility.Collapsed
            };
            _waveLine = new Polyline
            {
                StrokeThickness = 2.4,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Stroke = _waveGrad,
                Points = _wavePoints,
                Visibility = Visibility.Collapsed
            };
            _barCanvas.Children.Add(_waveGlow);
            _barCanvas.Children.Add(_waveLine);

            // Whisper-thin hover song pill (invisible at rest -> zero clutter!)
            _hoverTrackText = new TextBlock
            {
                Text = "",
                FontSize = 10.5,
                FontWeight = FontWeights.Medium,
                Foreground = FrozenBrushCache.Get(Color.FromArgb(245, 255, 255, 255)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 220
            };
            _hoverPill = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(9, 2.5, 9, 2.5),
                Background = FrozenBrushCache.Get(Color.FromArgb(148, 15, 23, 42)),
                BorderBrush = FrozenBrushCache.Get(Color.FromArgb(65, 255, 255, 255)),
                BorderThickness = new Thickness(0.8),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 1),
                Opacity = 0.0,
                IsHitTestVisible = false,
                Child = _hoverTrackText
            };

            root.Children.Add(_barCanvas);
            root.Children.Add(_hoverPill);

            // Practical micro-interactions right on the visualizer:
            // Hover -> reveal current track name; Click -> Play/Pause; Double-click -> Focus QQMusic; Wheel -> Volume!
            root.MouseEnter += (s, e) =>
            {
                if (!string.IsNullOrEmpty(_hoverTrackText.Text))
                    _hoverPill.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(150)));
            };
            root.MouseLeave += (s, e) => _hoverPill.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(220)));
            root.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (e.ClickCount >= 2)
                {
                    string aid = _activeAppId;
                    ThreadPool.QueueUserWorkItem(_ => SmtcBridge.FocusPlayerApp(aid));
                }
                else
                {
                    ThreadPool.QueueUserWorkItem(_ => SmtcBridge.SendCommand("toggle"));
                }
            };
            root.PreviewMouseWheel += (s, e) =>
            {
                e.Handled = true;
                double delta = e.Delta > 0 ? 0.04 : -0.04;
                double lv; bool mt;
                if (!string.IsNullOrEmpty(_activeAppId) && AppSessionVolumeHelper.ReadAppVolume(_activeAppId, _activeAppId, out lv, out mt))
                    AppSessionVolumeHelper.WriteAppVolume(_activeAppId, _activeAppId, lv + delta);
                else if (SystemVolumeHelper.Read(out lv, out mt))
                    SystemVolumeHelper.WriteLevel(lv + delta);
            };

            Content = root;

            SourceInitialized += (s, e) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                Native.ApplyDockWindowStyles(_hwnd, true);
                _isClickThrough = true;
                // Pin strictly to the desktop layer (BEHIND all user apps, immune to Win+D!)
                IntPtr deskHost = FindDesktopHostHwnd();
                if (deskHost != IntPtr.Zero)
                    Native.SetWindowLongPtr64(_hwnd, GWL_HWNDPARENT, deskHost);
                var src = HwndSource.FromHwnd(_hwnd);
                if (src != null) src.AddHook(WndProc);
                PinToDesktopLayer();
                RepositionAboveDock();
            };

            Loaded += (s, e) =>
            {
                RepositionAboveDock();
                ApplyPrefs();
                PollMediaAndPaletteAsync();
            };

            Closed += (s, e) =>
            {
                StopRender();
                _dsp.Dispose();
                if (_mediaPollTimer != null) _mediaPollTimer.Stop();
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

            _mediaPollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
            _mediaPollTimer.Tick += (s, e) => PollMediaAndPaletteAsync();
            _mediaPollTimer.Start();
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

        public void RepositionAboveDock()
        {
            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;
            double visW = (_prefs != null && _prefs.WidgetVisualizerWidth >= 160) ? _prefs.WidgetVisualizerWidth : 360.0;
            double visH = (_prefs != null && _prefs.WidgetVisualizerHeight >= 32) ? _prefs.WidgetVisualizerHeight : 64.0;
            double clampedW = Math.Max(180.0, Math.Min(sw - 120.0, visW));
            double clampedH = Math.Max(36.0, Math.Min(150.0, visH));

            Width = clampedW + 30.0;
            Height = clampedH + 26.0;
            _barCanvas.Width = clampedW;
            _barCanvas.Height = clampedH + 4.0;
            _barHost.Width = clampedW;
            _barHost.Height = clampedH + 4.0;

            // Proportionally refine bar thickness & distribute 36 bars cleanly edge-to-edge across the chosen width
            _barWidth = Math.Max(3.2, Math.Min(6.8, clampedW / 84.0));
            double step = (clampedW - _barWidth) / (TotalBars - 1);
            for (int i = 0; i < TotalBars; i++)
            {
                _barX[i] = i * step;
            }

            double shelfH = (_prefs != null ? _prefs.IconSize : 46.0) + 30.0;
            double bottomMargin = _prefs != null ? _prefs.BottomMargin : 14.0;
            Left = Math.Round((sw - Width) * 0.5);
            Top = Math.Round(sh - bottomMargin - shelfH - Height - 10.0);
        }

        public void SetSceneHidden(bool hidden)
        {
            if (_hiddenByScene == hidden) return;
            _hiddenByScene = hidden;
            if (!hidden && (_prefs == null || _prefs.WidgetShowVisualizer) && (_mediaPlaying || _dsp.IsAudioActive))
                StartRender();
        }

        public void ApplyPrefs()
        {
            FontFamily = L10n.UiFont;
            RepositionAboveDock();
            bool enabled = (_prefs == null || _prefs.WidgetShowVisualizer);
            string style = (_prefs != null && !string.IsNullOrEmpty(_prefs.WidgetVisualizerStyle)) ? _prefs.WidgetVisualizerStyle : "mirror";
            bool isWave = (style == "wave");

            _barHost.Visibility = isWave ? Visibility.Collapsed : Visibility.Visible;
            if (isWave) _barHost.Clear();
            _waveLine.Visibility = isWave ? Visibility.Visible : Visibility.Collapsed;
            _waveGlow.Visibility = isWave ? Visibility.Visible : Visibility.Collapsed;

            if (enabled)
            {
                _dsp.Start();
                Visibility = Visibility.Visible;
                if (!_hiddenByScene && (_mediaPlaying || _dsp.IsAudioActive || _curOpacity > 0.005))
                    StartRender();
            }
            else
            {
                StopRender();
                _dsp.Stop();
                Visibility = Visibility.Collapsed;
            }
        }

        private void StartRender()
        {
            if (_rendering) return;
            _rendering = true;
            _lastFrameSec = _clock.Elapsed.TotalSeconds;
            CompositionTarget.Rendering += OnRenderFrame;
        }

        private void StopRender()
        {
            if (!_rendering) return;
            _rendering = false;
            CompositionTarget.Rendering -= OnRenderFrame;
        }

        private void PollMediaAndPaletteAsync()
        {
            if (_prefs != null && !_prefs.WidgetShowVisualizer) return;
            // Wake VSync immediately if live audio started even before SMTC reports Playing
            bool audioLive = _dsp.IsAudioActive;
            if (!_hiddenByScene && audioLive && !_rendering) StartRender();
            // When completely idle & silent, halve SMTC poll frequency (~2.2s) for near-zero idle CPU!
            if (!_mediaPlaying && !audioLive && (++_idlePollSkip % 2 != 0)) return;
            if (Interlocked.CompareExchange(ref _pollInFlight, 1, 0) != 0) return;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var snap = SmtcBridge.QuerySnapshotCached(audioLive || _mediaPlaying ? 900 : 1800);
                    Color colA = _targetColorA;
                    Color colB = _targetColorB;
                    bool paletteUpdated = false;

                    if (snap.HasSession && snap.ArtKey != _lastArtKey)
                    {
                        _lastArtKey = snap.ArtKey ?? "";
                        if (snap.AlbumArt != null)
                        {
                            AlbumPaletteExtractor.Extract(snap.AlbumArt, out colA, out colB);
                            paletteUpdated = true;
                        }
                    }

                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _mediaPlaying = snap.HasSession && snap.IsPlaying;
                        _activeAppId = snap.SourceAppId ?? "";
                        if (snap.HasSession && !string.IsNullOrEmpty(snap.Title))
                            _hoverTrackText.Text = string.IsNullOrEmpty(snap.Artist) ? snap.Title : (snap.Title + " · " + snap.Artist);
                        else
                            _hoverTrackText.Text = "";

                        if (paletteUpdated)
                        {
                            _targetColorA = colA;
                            _targetColorB = colB;
                        }

                        if (!_hiddenByScene && (_mediaPlaying || _dsp.IsAudioActive))
                            StartRender();
                    }));
                }
                catch { }
                finally { Interlocked.Exchange(ref _pollInFlight, 0); }
            });
        }

        private static Color LerpColor(Color a, Color b, double t)
        {
            return Color.FromRgb(
                (byte)Math.Round(a.R + (b.R - a.R) * t),
                (byte)Math.Round(a.G + (b.G - a.G) * t),
                (byte)Math.Round(a.B + (b.B - a.B) * t));
        }

        private void OnRenderFrame(object sender, EventArgs e)
        {
            double now = _clock.Elapsed.TotalSeconds;
            double dt = Math.Max(0.001, Math.Min(0.05, now - _lastFrameSec));
            _lastFrameSec = now;

            bool audioAlive = _dsp.IsAudioActive;
            bool shouldShow = !_hiddenByScene && (_mediaPlaying || audioAlive);
            double targetOp = shouldShow ? 0.94 : 0.0;
            double opDecay = 1.0 - Math.Exp(-(shouldShow ? 8.5 : 4.8) * dt);
            _curOpacity += (targetOp - _curOpacity) * opDecay;
            if (Math.Abs(_curOpacity - Opacity) > 0.003) Opacity = _curOpacity;

            bool wantClickThrough = (_curOpacity < 0.15);
            if (wantClickThrough != _isClickThrough && _hwnd != IntPtr.Zero)
            {
                _isClickThrough = wantClickThrough;
                Native.ApplyDockWindowStyles(_hwnd, _isClickThrough);
            }

            if (!shouldShow && _curOpacity < 0.006)
            {
                _curOpacity = 0.0;
                if (Opacity > 0.0) Opacity = 0.0;
                StopRender();
                return;
            }
            if (_curOpacity < 0.01) return;

            // Smoothly morph palette toward active album cover dominant colors (~550ms VSync-rate invariant)
            double cAlpha = 1.0 - Math.Exp(-4.2 * dt);
            _curColorA = LerpColor(_curColorA, _targetColorA, cAlpha);
            _curColorB = LerpColor(_curColorB, _targetColorB, cAlpha);

            // Compute live real-time FFT + Bark-band beat-locked heights
            _dsp.ComputeBands(_halfBands, dt);

            string style = (_prefs != null && !string.IsNullOrEmpty(_prefs.WidgetVisualizerStyle)) ? _prefs.WidgetVisualizerStyle : "mirror";
            double gain = (_prefs != null && _prefs.WidgetVisualizerGain >= 0.4) ? _prefs.WidgetVisualizerGain : 1.0;
            double canvasH = _barCanvas.Height > 20 ? _barCanvas.Height : 68.0;
            double maxH = Math.Max(28.0, canvasH - 6.0);
            double minH = 4.0;

            if (style == "wave")
            {
                double spanW = Math.Max(160.0, _barCanvas.Width - 12.0);
                double leftPad = (_barCanvas.Width - spanW) * 0.5;
                for (int i = 0; i < TotalBars; i++)
                {
                    int bIdx = (i < HalfCount) ? (HalfCount - 1 - i) : (i - HalfCount);
                    double amp = Math.Min(1.0, _halfBands[bIdx] * gain);
                    double x = leftPad + spanW * i / (TotalBars - 1);
                    double y = (canvasH - 4.0) - amp * (maxH - 4.0);
                    _wavePoints[i] = new Point(x, y);
                }
                if (_lastWaveColB != _curColorB) { _lastWaveColB = _curColorB; _waveGrad.GradientStops[0].Color = _curColorB; }
                if (_lastWaveColA != _curColorA) { _lastWaveColA = _curColorA; _waveGrad.GradientStops[1].Color = _curColorA; }
                return;
            }

            bool centeredMirror = (style == "mirror");
            bool dirty = false;
            for (int i = 0; i < TotalBars; i++)
            {
                // Symmetrical from center outward: index 0 (bass) at center, index 17 (treble shimmer) at edges!
                int bIdx = (i < HalfCount) ? (HalfCount - 1 - i) : (i - HalfCount);
                double amp = Math.Min(1.0, _halfBands[bIdx] * gain);
                double h = minH + amp * (maxH - minH);

                if (Math.Abs(_lastBarH[i] - h) > 0.2)
                {
                    _lastBarH[i] = h;
                    dirty = true;
                }
                double topY = centeredMirror ? ((canvasH - _lastBarH[i]) * 0.5) : ((canvasH - 2.0) - _lastBarH[i]);
                if (Math.Abs(_lastBarY[i] - topY) > 0.2)
                {
                    _lastBarY[i] = topY;
                    dirty = true;
                }

                // Smooth radial color interpolation from album Primary (center) -> Secondary (wings)
                double distNorm = (double)bIdx / (HalfCount - 1);
                Color barCol = LerpColor(_curColorA, _curColorB, distNorm);
                byte alpha = (byte)Math.Round(165 + 90 * Math.Min(1.0, amp * 1.2 + _dsp.BeatIntensity * 0.25));
                Color nextCol = Color.FromArgb(alpha, barCol.R, barCol.G, barCol.B);
                if (_lastBarColors[i] != nextCol)
                {
                    _lastBarColors[i] = nextCol;
                    _barBrushes[i].Color = nextCol;
                    dirty = true;
                }
            }
            if (dirty)
            {
                _barHost.RenderBars(TotalBars, _barX, _lastBarH, _lastBarY, _barBrushes, _barWidth);
            }
        }
    }
}
