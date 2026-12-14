using System.Diagnostics;

namespace Desuwa.CorePlugin.Sources.Audio;

internal sealed class Radix2Fft {
    public const int FftSize = 2048;
    public const int BandCount = 64;

    const float MinFreqHz = 25f;
    const float MaxFreqHz = 16000f;
    const float SilenceThresholdRms = 1e-4f;
    const float SilenceHoldSeconds = 1.2f;

    readonly float[] _ringBuffer = new float[FftSize];
    readonly float[] _window = new float[FftSize];
    readonly int[] _bitReverse = new int[FftSize];
    readonly float[] _cosTable = new float[FftSize / 2];
    readonly float[] _sinTable = new float[FftSize / 2];
    readonly float[] _real = new float[FftSize];
    readonly float[] _imag = new float[FftSize];
    readonly float[] _magnitudes = new float[FftSize / 2];

    readonly float[] _bandLowBin = new float[BandCount];
    readonly float[] _bandHighBin = new float[BandCount];
    readonly float[] _bandTilt = new float[BandCount];

    int _ringPos;
    int _cachedSampleRate;
    long _lastActiveTicks;
    bool _hasActiveAudio;

    public Radix2Fft() {
        int logN = 11; // log2(2048)
        for (int i = 0; i < FftSize; i++) {
            _window[i] = 0.5f * (1f - MathF.Cos(2f * MathF.PI * i / (FftSize - 1)));
            _bitReverse[i] = ReverseBits(i, logN);
        }

        for (int k = 0; k < FftSize / 2; k++) {
            float angle = -2f * MathF.PI * k / FftSize;
            _cosTable[k] = MathF.Cos(angle);
            _sinTable[k] = MathF.Sin(angle);
        }
    }

    public void Reset() {
        Array.Clear(_ringBuffer);
        _ringPos = 0;
        _hasActiveAudio = false;
        _lastActiveTicks = 0;
    }

    public void PushAndCompute(ReadOnlySpan<float> monoSamples, int sampleRate, Span<float> bandsOut, out float energy, out bool isSilent) {
        if (monoSamples.IsEmpty) {
            energy = 0f;
            isSilent = !_hasActiveAudio;
            return;
        }

        if (_cachedSampleRate != sampleRate && sampleRate > 0)
            RebuildBandMapping(sampleRate);

        for (int i = 0; i < monoSamples.Length; i++) {
            _ringBuffer[_ringPos] = monoSamples[i];
            if (++_ringPos == FftSize)
                _ringPos = 0;
        }

        // Copy chronological windowed samples into bit-reversed slots and compute RMS energy.
        double sumSq = 0;
        int pos = _ringPos;
        for (int n = 0; n < FftSize; n++) {
            float sample = _ringBuffer[pos];
            sumSq += sample * (double)sample;
            int rev = _bitReverse[n];
            _real[rev] = sample * _window[n];
            _imag[rev] = 0f;
            if (++pos == FftSize)
                pos = 0;
        }

        float rms = MathF.Sqrt((float)(sumSq / FftSize));
        long now = Stopwatch.GetTimestamp();

        if (rms >= SilenceThresholdRms) {
            _lastActiveTicks = now;
            _hasActiveAudio = true;
            isSilent = false;
        } else if (_hasActiveAudio && (now - _lastActiveTicks) < (long)(Stopwatch.Frequency * SilenceHoldSeconds)) {
            isSilent = false;
        } else {
            _hasActiveAudio = false;
            isSilent = true;
            bandsOut.Clear();
            energy = 0f;
            return;
        }

        ExecuteInPlace();

        // Normalize for Hann window coherent gain (0.5) and one-sided spectrum (2 / N).
        const float scale = 4f / FftSize;
        int half = FftSize / 2;
        _magnitudes[0] = 0f; // Ignore DC offset
        for (int k = 1; k < half; k++) {
            float re = _real[k];
            float im = _imag[k];
            _magnitudes[k] = MathF.Sqrt(re * re + im * im) * scale;
        }

        int count = Math.Min(bandsOut.Length, BandCount);
        for (int b = 0; b < count; b++) {
            float lowBin = _bandLowBin[b];
            float highBin = _bandHighBin[b];

            float rawMag;
            if (highBin - lowBin < 1f) {
                float center = Math.Clamp(0.5f * (lowBin + highBin), 1f, half - 1.001f);
                int idx = (int)center;
                float frac = center - idx;
                rawMag = _magnitudes[idx] * (1f - frac) + _magnitudes[idx + 1] * frac;
            } else {
                int start = Math.Clamp((int)MathF.Floor(lowBin), 1, half - 1);
                int end = Math.Clamp((int)MathF.Ceiling(highBin), start, half - 1);
                float maxMag = 0f;
                float sumMagSq = 0f;
                int bins = end - start + 1;
                for (int k = start; k <= end; k++) {
                    float m = _magnitudes[k];
                    if (m > maxMag)
                        maxMag = m;
                    sumMagSq += m * m;
                }
                float rmsMag = MathF.Sqrt(sumMagSq / bins);
                rawMag = 0.65f * maxMag + 0.35f * rmsMag;
            }

            float compensated = rawMag * _bandTilt[b];
            float db = 20f * MathF.Log10(MathF.Max(compensated, 1e-6f));
            float norm = Math.Clamp((db + 64f) / 60f, 0f, 1f);
            bandsOut[b] = MathF.Pow(norm, 1.15f);
        }

        // Perceptual energy in [0, 1]
        float energyDb = 20f * MathF.Log10(MathF.Max(rms, 1e-5f));
        energy = Math.Clamp((energyDb + 54f) / 50f, 0f, 1f);
    }

    void ExecuteInPlace() {
        for (int len = 2; len <= FftSize; len <<= 1) {
            int halfLen = len >> 1;
            int step = FftSize / len;

            for (int i = 0; i < FftSize; i += len) {
                for (int j = 0; j < halfLen; j++) {
                    int twIdx = j * step;
                    float wr = _cosTable[twIdx];
                    float wi = _sinTable[twIdx];

                    int evenIdx = i + j;
                    int oddIdx = evenIdx + halfLen;

                    float oddR = _real[oddIdx];
                    float oddI = _imag[oddIdx];
                    float tR = wr * oddR - wi * oddI;
                    float tI = wr * oddI + wi * oddR;

                    float evenR = _real[evenIdx];
                    float evenI = _imag[evenIdx];

                    _real[evenIdx] = evenR + tR;
                    _imag[evenIdx] = evenI + tI;
                    _real[oddIdx] = evenR - tR;
                    _imag[oddIdx] = evenI - tI;
                }
            }
        }
    }

    void RebuildBandMapping(int sampleRate) {
        _cachedSampleRate = sampleRate;
        float maxFreq = MathF.Min(MaxFreqHz, sampleRate * 0.45f);
        float minFreq = MathF.Min(MinFreqHz, maxFreq * 0.5f);
        float ratio = maxFreq / minFreq;
        float binScale = (float)FftSize / sampleRate;

        for (int b = 0; b < BandCount; b++) {
            float f0 = minFreq * MathF.Pow(ratio, (float)b / BandCount);
            float f1 = minFreq * MathF.Pow(ratio, (float)(b + 1) / BandCount);
            float fc = MathF.Sqrt(f0 * f1);

            _bandLowBin[b] = f0 * binScale;
            _bandHighBin[b] = f1 * binScale;
            // Gentle +3 dB/octave-style tilt around 250 Hz so bass and treble feel balanced.
            _bandTilt[b] = Math.Clamp(MathF.Pow(fc / 250f, 0.30f), 0.72f, 3.6f);
        }
    }

    static int ReverseBits(int value, int bitCount) {
        int result = 0;
        for (int i = 0; i < bitCount; i++) {
            result = (result << 1) | (value & 1);
            value >>= 1;
        }
        return result;
    }
}
