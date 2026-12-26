// 鲸语 —— WASAPI 麦克风录音（默认录音设备、共享模式、轮询采集）
//
// 为什么不用 winmm：现代 Windows 的 Realtek 驱动已经不支持 waveIn（MME），
// waveInOpen 一律返回 MMSYSERR_ERROR。WASAPI 是系统现役接口，零依赖。
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DshRecorder
{
    class WasapiRecorder : IDisposable
    {
        // ---- COM 定义 ----
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams,
                [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            [PreserveSig] int OpenPropertyStore(int access, out IntPtr properties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out int state);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IMMDevice device);
        }

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetAt(int index, out PROPERTYKEY key);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
            [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
            [PreserveSig] int Commit();
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PROPERTYKEY
        {
            public Guid fmtid;
            public int pid;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PROPVARIANT
        {
            public ushort vt, r1, r2, r3;
            public IntPtr p;
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioClient
        {
            [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
            [PreserveSig] int GetBufferSize(out uint frames);
            [PreserveSig] int GetStreamLatency(out long latency);
            [PreserveSig] int GetCurrentPadding(out uint padding);
            [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
            [PreserveSig] int GetMixFormat(out IntPtr format);
            [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minPeriod);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr evt);
            [PreserveSig] int GetService(ref Guid iid, out IntPtr service);
        }

        [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out int flags, out long devicePosition, out long qpcPosition);
            [PreserveSig] int ReleaseBuffer(uint frames);
            [PreserveSig] int GetNextPacketSize(out uint frames);
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct WAVEFORMATEX
        {
            public ushort wFormatTag, nChannels;
            public uint nSamplesPerSec, nAvgBytesPerSec;
            public ushort nBlockAlign, wBitsPerSample, cbSize;
        }

        const int eCapture = 1;
        const int eConsole = 0;
        const int CLSCTX_ALL = 23;
        const int SHAREMODE_SHARED = 0;
        const int AUDCLNT_BUFFERFLAGS_SILENT = 0x2;

        readonly string _path;
        Thread _thread;
        volatile bool _running;
        IAudioClient _client;
        IAudioCaptureClient _capture;
        FileStream _fs;
        long _dataLen;
        ushort _channels = 2;
        uint _rate = 48000;
        bool _isFloat = true;
        Exception _error;
        volatile float _level;

        int _deviceIndex;
        string _deviceName = "";
        bool _loopback;                 // true = 录默认播放设备（电脑声，WASAPI loopback）
        System.Diagnostics.Stopwatch _sw;

        public WasapiRecorder(string path, int deviceIndex = -1, bool loopback = false)
        {
            _path = path;
            _deviceIndex = deviceIndex;
            _loopback = loopback;
        }

        public string DeviceName { get { return _deviceName; } }

        /// <summary>列出所有活动录音设备（名称）。</summary>
        public static List<string> ListDevices()
        {
            var names = new List<string>();
            try
            {
                var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                IMMDeviceCollection col;
                if (en.EnumAudioEndpoints(eCapture, 1, out col) != 0) return names;
                uint n;
                col.GetCount(out n);
                for (uint i = 0; i < n; i++)
                {
                    IMMDevice d;
                    names.Add(col.Item(i, out d) == 0 ? GetFriendlyName(d) : "?");
                }
            }
            catch { }
            return names;
        }

        static string GetFriendlyName(IMMDevice dev)
        {
            IntPtr psPtr;
            if (dev.OpenPropertyStore(0, out psPtr) != 0) return "?";
            try
            {
                var ps = (IPropertyStore)Marshal.GetObjectForIUnknown(psPtr);
                var key = new PROPERTYKEY
                {
                    fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
                    pid = 14,
                };
                PROPVARIANT pv;
                if (ps.GetValue(ref key, out pv) == 0 && pv.vt == 31 && pv.p != IntPtr.Zero)
                    return Marshal.PtrToStringUni(pv.p);
            }
            catch { }
            return "?";
        }
        public Exception Error { get { return _error; } }

        /// <summary>当前音量电平（0~1，RMS）。</summary>
        public float Level { get { return _level; } }

        public void Start()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path));

            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            IMMDevice dev = null;
            int hr = 0;

            if (_loopback)
            {
                hr = en.GetDefaultAudioEndpoint(0, eConsole, out dev);   // eRender
                _deviceName = "(电脑声)";
            }
            else
            {
                if (_deviceIndex >= 0)
                {
                    IMMDeviceCollection col;
                    if (en.EnumAudioEndpoints(eCapture, 1, out col) == 0)
                    {
                        uint n = 0;
                        col.GetCount(out n);
                        if (_deviceIndex < (int)n) hr = col.Item((uint)_deviceIndex, out dev);
                    }
                }
                if (dev == null)
                {
                    hr = en.GetDefaultAudioEndpoint(eCapture, eConsole, out dev);
                    _deviceName = "(默认)";
                }
                else
                {
                    _deviceName = GetFriendlyName(dev);
                }
            }
            if (hr != 0 || dev == null)
                throw new Exception("找不到录音设备（HRESULT 0x" + hr.ToString("X8") + "）");

            Guid iidClient = typeof(IAudioClient).GUID;
            object clientObj;
            hr = dev.Activate(ref iidClient, CLSCTX_ALL, IntPtr.Zero, out clientObj);
            if (hr != 0) throw new Exception("打开音频设备失败（HRESULT 0x" + hr.ToString("X8") + "）");
            _client = (IAudioClient)clientObj;

            IntPtr fmtPtr;
            hr = _client.GetMixFormat(out fmtPtr);
            if (hr != 0) throw new Exception("读取设备格式失败（HRESULT 0x" + hr.ToString("X8") + "）");

            var fmt = (WAVEFORMATEX)Marshal.PtrToStructure(fmtPtr, typeof(WAVEFORMATEX));
            _channels = fmt.nChannels;
            _rate = fmt.nSamplesPerSec;
            _isFloat = fmt.wBitsPerSample == 32;

            // 1 秒缓冲，共享模式、轮询；loopback 需 AUDCLNT_STREAMFLAGS_LOOPBACK (0x20000)
            hr = _client.Initialize(SHAREMODE_SHARED, _loopback ? 0x20000 : 0, 10000000, 0, fmtPtr, IntPtr.Zero);
            if (hr != 0) throw new Exception("初始化音频客户端失败（HRESULT 0x" + hr.ToString("X8") + "）");

            Guid iidCap = typeof(IAudioCaptureClient).GUID;
            IntPtr capPtr;
            hr = _client.GetService(ref iidCap, out capPtr);
            if (hr != 0) throw new Exception("获取采集接口失败（HRESULT 0x" + hr.ToString("X8") + "）");
            _capture = (IAudioCaptureClient)Marshal.GetObjectForIUnknown(capPtr);

            _fs = new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.Read);
            _fs.Write(new byte[44], 0, 44);
            _dataLen = 0;

            hr = _client.Start();
            if (hr != 0) throw new Exception("启动采集失败（HRESULT 0x" + hr.ToString("X8") + "）");

            _running = true;
            _sw = System.Diagnostics.Stopwatch.StartNew();
            _thread = new Thread(Loop) { IsBackground = true, Name = "wasapi-capture" };
            _thread.Start();
        }

        void Loop()
        {
            var conv = new byte[64 * 1024];
            try
            {
                while (_running)
                {
                    uint packet;
                    if (_capture.GetNextPacketSize(out packet) != 0) break;
                    while (packet > 0 && _running)
                    {
                        IntPtr data;
                        uint frames;
                        int flags;
                        long dp, qp;
                        int hr = _capture.GetBuffer(out data, out frames, out flags, out dp, out qp);
                        if (hr != 0) break;

                        int bytesIn = (int)frames * _channels * (_isFloat ? 4 : 2);
                        int bytesOut = (int)frames * _channels * 2;
                        if (bytesIn > 0 && (flags & AUDCLNT_BUFFERFLAGS_SILENT) == 0)
                        {
                            if (conv.Length < bytesIn) conv = new byte[bytesIn];
                            float[] tmp = _isFloat ? new float[frames * _channels] : null;
                            if (_isFloat)
                            {
                                // float32 → 16bit PCM（输出每样本 2 字节）
                                Marshal.Copy(data, tmp, 0, tmp.Length);
                                for (int i = 0; i < tmp.Length; i++)
                                {
                                    int v = (int)(tmp[i] * 32767f);
                                    if (v > 32767) v = 32767;
                                    if (v < -32768) v = -32768;
                                    conv[i * 2] = (byte)(v & 0xFF);
                                    conv[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
                                }
                            }
                            else
                            {
                                Marshal.Copy(data, conv, 0, bytesIn);
                                bytesOut = bytesIn;
                            }
                            _fs.Write(conv, 0, bytesOut);
                            _dataLen += bytesOut;

                            // 算电平（RMS）
                            if (tmp != null)
                            {
                                float sum = 0;
                                for (int i = 0; i < tmp.Length; i++) sum += tmp[i] * tmp[i];
                                _level = (float)Math.Sqrt(sum / tmp.Length);
                            }
                        }
                        else if (bytesIn > 0)
                        {
                            // 静音也要占位，保证时间轴正确
                            Array.Clear(conv, 0, bytesOut);
                            _fs.Write(conv, 0, bytesOut);
                            _dataLen += bytesOut;
                        }
                        _capture.ReleaseBuffer(frames);
                        if (_capture.GetNextPacketSize(out packet) != 0) break;
                    }
                    Thread.Sleep(10);
                }
            }
            catch (Exception ex) { _error = ex; }
        }

        public void Stop()
        {
            _running = false;
            try { if (_thread != null) _thread.Join(1000); } catch { }
            try { if (_client != null) _client.Stop(); } catch { }
            try
            {
                if (_fs != null)
                {
                    // loopback 在没有声音播放时不产生数据包：按录制时长补静音，避免音轨比视频短
                    if (_loopback && _sw != null)
                    {
                        long expect = (long)(_sw.Elapsed.TotalSeconds * _rate) * _channels * 2;   // 按帧对齐
                        long gap = expect - _dataLen;
                        if (gap > 0)
                        {
                            byte[] zeros = new byte[8192];
                            while (gap > 0)
                            {
                                int n = (int)Math.Min(gap, zeros.Length);
                                _fs.Write(zeros, 0, n);
                                gap -= n;
                            }
                            _dataLen = expect;
                        }
                    }
                    WriteHeader(_fs, _dataLen);
                    _fs.Flush();
                    _fs.Dispose();
                    _fs = null;
                }
            }
            catch { }
        }

        void WriteHeader(Stream s, long dataLen)
        {
            var w = new BinaryWriter(s, Encoding.ASCII, true);
            s.Position = 0;
            w.Write(Encoding.ASCII.GetBytes("RIFF"));
            w.Write((int)(36 + dataLen));
            w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16);
            w.Write((short)1);              // PCM
            w.Write((short)_channels);
            w.Write((int)_rate);
            w.Write((int)(_rate * _channels * 2));
            w.Write((short)(_channels * 2));
            w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data"));
            w.Write((int)dataLen);
            w.Flush();
        }

        public void Dispose() { Stop(); }
    }
}