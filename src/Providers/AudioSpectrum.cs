using System.Numerics;
using System.Runtime.InteropServices;

namespace LiteGlass.Providers;

/// <summary>
/// Captures desktop loopback audio via raw WASAPI COM vtables and computes a
/// pre-allocated 512-point radix-2 FFT into 24 logarithmic spectrum bars.
/// Automatically enters low-power silence backoff when no audio is playing.
/// </summary>
public sealed unsafe partial class AudioSpectrum : IDisposable
{
    public const int BandCount = 24;
    private const int FftSize = 512;

    private const uint COINIT_MULTITHREADED = 0x0;
    private const uint CLSCTX_ALL = 23;
    private const int eRender = 0;
    private const int eMultimedia = 1;
    private const int AUDCLNT_SHAREMODE_SHARED = 0;
    private const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
    private const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x00000002;
    private const ushort WAVE_FORMAT_PCM = 1;
    private const ushort WAVE_FORMAT_IEEE_FLOAT = 3;
    private const ushort WAVE_FORMAT_EXTENSIBLE = 0xFFFE;

    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    private static readonly Guid IID_IAudioCaptureClient = new("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
    private static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new("00000003-0000-0010-8000-00AA00389B71");

    private readonly float[] _ringBuffer = new float[FftSize];
    private readonly float[] _window = new float[FftSize];
    private readonly float[] _fftReal = new float[FftSize];
    private readonly float[] _fftImag = new float[FftSize];
    private readonly float[] _bands = new float[BandCount];
    private readonly float[] _readBands = new float[BandCount];
    private readonly object _bandLock = new();

    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _captureThread;

    private int _ringWritePos;
    private int _sampleRate = 48000;
    private long _lastActiveSoundTicks;
    private volatile bool _paused;

    public bool IsReceivingAudio =>
        !_paused && (Environment.TickCount64 - Interlocked.Read(ref _lastActiveSoundTicks)) < 450;

    public AudioSpectrum()
    {
        for (int i = 0; i < FftSize; i++)
        {
            _window[i] = 0.5f * (1f - MathF.Cos(2f * MathF.PI * i / (FftSize - 1)));
        }

        _captureThread = new Thread(CaptureLoop)
        {
            IsBackground = true,
            Name = "LiteGlass-WASAPI",
            Priority = ThreadPriority.BelowNormal
        };
        _captureThread.Start();
    }

    public void SetPaused(bool paused) => _paused = paused;

    public void CopyBands(Span<float> destination)
    {
        int len = Math.Min(destination.Length, BandCount);
        lock (_bandLock)
        {
            _bands.AsSpan(0, len).CopyTo(destination);
        }
    }

    private void CaptureLoop()
    {
        CoInitializeEx(0, COINIT_MULTITHREADED);

        try
        {
            while (!_cts.IsCancellationRequested)
            {
                if (_paused)
                {
                    DecayBandsToZero();
                    Thread.Sleep(200);
                    continue;
                }

                RunCaptureSession();
                if (!_cts.IsCancellationRequested)
                {
                    Thread.Sleep(500);
                }
            }
        }
        finally
        {
            CoUninitialize();
        }
    }

    private void RunCaptureSession()
    {
        nint enumerator = 0;
        nint device = 0;
        nint audioClient = 0;
        nint captureClient = 0;
        void* mixFormatPtr = null;

        try
        {
            Guid clsid = CLSID_MMDeviceEnumerator;
            Guid iidEnum = IID_IMMDeviceEnumerator;
            if (CoCreateInstance(&clsid, 0, CLSCTX_ALL, &iidEnum, &enumerator) != 0 || enumerator == 0)
            {
                return;
            }

            // IMMDeviceEnumerator::GetDefaultAudioEndpoint (slot 4)
            var getDefaultEndpoint = (delegate* unmanaged[Stdcall]<nint, int, int, nint*, int>)(*(*(void***)enumerator + 4));
            if (getDefaultEndpoint(enumerator, eRender, eMultimedia, &device) != 0 || device == 0)
            {
                return;
            }

            // IMMDevice::Activate (slot 3)
            Guid iidAudioClient = IID_IAudioClient;
            var activate = (delegate* unmanaged[Stdcall]<nint, Guid*, uint, nint, nint*, int>)(*(*(void***)device + 3));
            if (activate(device, &iidAudioClient, CLSCTX_ALL, 0, &audioClient) != 0 || audioClient == 0)
            {
                return;
            }

            // IAudioClient::GetMixFormat (slot 8)
            var getMixFormat = (delegate* unmanaged[Stdcall]<nint, void**, int>)(*(*(void***)audioClient + 8));
            if (getMixFormat(audioClient, &mixFormatPtr) != 0 || mixFormatPtr == null)
            {
                return;
            }

            WAVEFORMATEX* fmt = (WAVEFORMATEX*)mixFormatPtr;
            _sampleRate = (int)Math.Clamp(fmt->nSamplesPerSec, 8000u, 192000u);
            ushort channels = Math.Max((ushort)1, fmt->nChannels);
            ushort bitsPerSample = fmt->wBitsPerSample;
            bool isFloat = IsFloatFormat(fmt);

            // IAudioClient::Initialize (slot 3) - 40ms buffer (400,000 * 100ns)
            var initialize = (delegate* unmanaged[Stdcall]<nint, int, uint, long, long, void*, Guid*, int>)(*(*(void***)audioClient + 3));
            if (initialize(audioClient, AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK, 400_000, 0, mixFormatPtr, null) != 0)
            {
                return;
            }

            // IAudioClient::GetService (slot 14)
            Guid iidCapture = IID_IAudioCaptureClient;
            var getService = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)(*(*(void***)audioClient + 14));
            if (getService(audioClient, &iidCapture, &captureClient) != 0 || captureClient == 0)
            {
                return;
            }

            // IAudioClient::Start (slot 10)
            var start = (delegate* unmanaged[Stdcall]<nint, int>)(*(*(void***)audioClient + 10));
            if (start(audioClient) != 0)
            {
                return;
            }

            var getNextPacketSize = (delegate* unmanaged[Stdcall]<nint, uint*, int>)(*(*(void***)captureClient + 5));
            var getBuffer = (delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, ulong*, ulong*, int>)(*(*(void***)captureClient + 3));
            var releaseBuffer = (delegate* unmanaged[Stdcall]<nint, uint, int>)(*(*(void***)captureClient + 4));

            int silentTicks = 0;

            while (!_cts.IsCancellationRequested)
            {
                if (_paused)
                {
                    DecayBandsToZero();
                    Thread.Sleep(100);
                    continue;
                }

                uint packetLength = 0;
                int hr = getNextPacketSize(captureClient, &packetLength);
                if (hr < 0)
                {
                    break; // Device invalidated / disconnected; outer loop will re-acquire.
                }

                bool hadNonSilentPacket = false;

                while (packetLength > 0 && !_cts.IsCancellationRequested)
                {
                    byte* data = null;
                    uint numFrames = 0;
                    uint flags = 0;
                    ulong devPos = 0;
                    ulong qpcPos = 0;

                    hr = getBuffer(captureClient, &data, &numFrames, &flags, &devPos, &qpcPos);
                    if (hr < 0)
                    {
                        break;
                    }

                    if ((flags & AUDCLNT_BUFFERFLAGS_SILENT) == 0 && data != null && numFrames > 0)
                    {
                        if (PushSamplesAndCheckSignal(data, numFrames, channels, bitsPerSample, isFloat))
                        {
                            hadNonSilentPacket = true;
                        }
                    }

                    releaseBuffer(captureClient, numFrames);
                    if (getNextPacketSize(captureClient, &packetLength) < 0)
                    {
                        packetLength = 0;
                    }
                }

                if (hadNonSilentPacket)
                {
                    silentTicks = 0;
                    Interlocked.Exchange(ref _lastActiveSoundTicks, Environment.TickCount64);
                    ComputeFftBands();
                    Thread.Sleep(24); // ~30-40 Hz capture cadence only when audio is active
                }
                else
                {
                    silentTicks++;
                    if (silentTicks <= 15)
                    {
                        DecayBandsToZero();
                        Thread.Sleep(33);
                    }
                    else
                    {
                        // Idle silence backoff: <0.05% CPU when nothing is playing
                        Thread.Sleep(90);
                    }
                }
            }

            var stop = (delegate* unmanaged[Stdcall]<nint, int>)(*(*(void***)audioClient + 11));
            stop(audioClient);
        }
        finally
        {
            if (mixFormatPtr != null) CoTaskMemFree(mixFormatPtr);
            ReleaseCom(captureClient);
            ReleaseCom(audioClient);
            ReleaseCom(device);
            ReleaseCom(enumerator);
        }
    }

    private static bool IsFloatFormat(WAVEFORMATEX* fmt)
    {
        if (fmt->wFormatTag == WAVE_FORMAT_IEEE_FLOAT)
        {
            return true;
        }

        if (fmt->wFormatTag == WAVE_FORMAT_EXTENSIBLE && fmt->cbSize >= 22)
        {
            WAVEFORMATEXTENSIBLE* ext = (WAVEFORMATEXTENSIBLE*)fmt;
            return ext->SubFormat == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;
        }

        return fmt->wFormatTag != WAVE_FORMAT_PCM && fmt->wBitsPerSample == 32;
    }

    private bool PushSamplesAndCheckSignal(byte* data, uint frames, ushort channels, ushort bitsPerSample, bool isFloat)
    {
        float peak = 0f;

        if (isFloat && bitsPerSample == 32)
        {
            float* samples = (float*)data;
            for (uint f = 0; f < frames; f++)
            {
                float mono = 0f;
                uint baseIdx = f * channels;
                for (int c = 0; c < channels; c++)
                {
                    mono += samples[baseIdx + c];
                }
                mono /= channels;

                float abs = MathF.Abs(mono);
                if (abs > peak) peak = abs;

                _ringBuffer[_ringWritePos] = mono;
                _ringWritePos = (_ringWritePos + 1) & (FftSize - 1);
            }
        }
        else if (bitsPerSample == 16)
        {
            short* samples = (short*)data;
            const float invScale = 1f / 32768f;
            for (uint f = 0; f < frames; f++)
            {
                float mono = 0f;
                uint baseIdx = f * channels;
                for (int c = 0; c < channels; c++)
                {
                    mono += samples[baseIdx + c] * invScale;
                }
                mono /= channels;

                float abs = MathF.Abs(mono);
                if (abs > peak) peak = abs;

                _ringBuffer[_ringWritePos] = mono;
                _ringWritePos = (_ringWritePos + 1) & (FftSize - 1);
            }
        }

        return peak > 0.0008f;
    }

    private void ComputeFftBands()
    {
        // Copy ring buffer in chronological order with Hann window applied.
        int readIdx = _ringWritePos;
        for (int i = 0; i < FftSize; i++)
        {
            _fftReal[i] = _ringBuffer[readIdx] * _window[i];
            _fftImag[i] = 0f;
            readIdx = (readIdx + 1) & (FftSize - 1);
        }

        Radix2Fft(_fftReal, _fftImag);

        // Map FFT bins logarithmically across 24 bands (45 Hz .. 15 kHz).
        float binHz = (float)_sampleRate / FftSize;
        const float minFreq = 45f;
        const float maxFreq = 15000f;
        float logRatio = MathF.Log(maxFreq / minFreq);

        for (int b = 0; b < BandCount; b++)
        {
            float f0 = minFreq * MathF.Exp(logRatio * b / BandCount);
            float f1 = minFreq * MathF.Exp(logRatio * (b + 1) / BandCount);

            int binStart = Math.Clamp((int)(f0 / binHz), 1, FftSize / 2 - 1);
            int binEnd = Math.Clamp((int)MathF.Ceiling(f1 / binHz), binStart, FftSize / 2 - 1);

            float maxMag = 0f;
            for (int bin = binStart; bin <= binEnd; bin++)
            {
                float re = _fftReal[bin];
                float im = _fftImag[bin];
                float mag = MathF.Sqrt(re * re + im * im) / (FftSize * 0.25f);
                if (mag > maxMag) maxMag = mag;
            }

            // Perceptual dB compression to 0..1
            float db = 20f * MathF.Log10(maxMag + 1e-5f);
            float normalized = Math.Clamp((db + 52f) / 46f, 0f, 1f);
            _readBands[b] = normalized;
        }

        lock (_bandLock)
        {
            for (int b = 0; b < BandCount; b++)
            {
                float target = _readBands[b];
                float current = _bands[b];
                _bands[b] = target > current
                    ? current + (target - current) * 0.62f
                    : current + (target - current) * 0.25f;
            }
        }
    }

    private void DecayBandsToZero()
    {
        lock (_bandLock)
        {
            for (int b = 0; b < BandCount; b++)
            {
                _bands[b] *= 0.72f;
                if (_bands[b] < 0.01f) _bands[b] = 0f;
            }
        }
    }

    /// <summary>
    /// In-place iterative Cooley-Tukey radix-2 FFT (zero allocations).
    /// </summary>
    private static void Radix2Fft(float[] real, float[] imag)
    {
        int n = real.Length;
        int logN = BitOperations.Log2((uint)n);

        for (int i = 0; i < n; i++)
        {
            int j = ReverseBits(i, logN);
            if (j > i)
            {
                (real[i], real[j]) = (real[j], real[i]);
                (imag[i], imag[j]) = (imag[j], imag[i]);
            }
        }

        for (int size = 2; size <= n; size <<= 1)
        {
            int half = size >> 1;
            float angleStep = -2f * MathF.PI / size;

            for (int start = 0; start < n; start += size)
            {
                for (int k = 0; k < half; k++)
                {
                    float angle = angleStep * k;
                    float wr = MathF.Cos(angle);
                    float wi = MathF.Sin(angle);

                    int even = start + k;
                    int odd = even + half;

                    float tr = wr * real[odd] - wi * imag[odd];
                    float ti = wr * imag[odd] + wi * real[odd];

                    real[odd] = real[even] - tr;
                    imag[odd] = imag[even] - ti;
                    real[even] += tr;
                    imag[even] += ti;
                }
            }
        }
    }

    private static int ReverseBits(int value, int bits)
    {
        int result = 0;
        for (int i = 0; i < bits; i++)
        {
            result = (result << 1) | (value & 1);
            value >>= 1;
        }
        return result;
    }

    private static void ReleaseCom(nint ptr)
    {
        if (ptr != 0)
        {
            var release = (delegate* unmanaged[Stdcall]<nint, uint>)(*(*(void***)ptr + 2));
            release(ptr);
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        if (_captureThread.IsAlive)
        {
            _captureThread.Join(500);
        }
        _cts.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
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

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WAVEFORMATEXTENSIBLE
    {
        public WAVEFORMATEX Format;
        public ushort Samples;
        public uint dwChannelMask;
        public Guid SubFormat;
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint pvReserved, uint dwCoInit);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(Guid* rclsid, nint pUnkOuter, uint dwClsContext, Guid* riid, nint* ppv);

    [LibraryImport("ole32.dll")]
    private static partial void CoTaskMemFree(void* pv);
}
