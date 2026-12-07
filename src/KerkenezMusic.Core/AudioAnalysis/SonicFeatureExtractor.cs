using KerkenezMusic.Core.Models;

namespace KerkenezMusic.Core.AudioAnalysis;

public static class SonicFeatureExtractor
{
    private const int FftSize = 512;
    private const int HopSize = 256;
    private const int HalfBins = FftSize / 2;

    private static readonly float[] HannWindow = BuildHannWindow(FftSize);

    public static TrackSonicFeatures Extract(
        string trackUri,
        long fileSizeBytes,
        long lastWriteUtcTicks,
        ReadOnlySpan<float> monoSamples,
        int sampleRate)
    {
        if (monoSamples.Length < FftSize || sampleRate <= 0)
        {
            return new TrackSonicFeatures
            {
                TrackUri = trackUri,
                FileSizeBytes = fileSizeBytes,
                LastWriteUtcTicks = lastWriteUtcTicks,
                SilenceRatio = 1.0f,
                TempoBpm = 120.0f
            };
        }

        // Global RMS & zero-crossing rate
        double sumSq = 0;
        int zcrCrossings = 0;
        float prev = monoSamples[0];
        for (int i = 0; i < monoSamples.Length; i++)
        {
            float s = monoSamples[i];
            sumSq += s * (double)s;
            if (i > 0 && ((s >= 0f && prev < 0f) || (s < 0f && prev >= 0f)))
                zcrCrossings++;
            prev = s;
        }

        double globalRms = Math.Sqrt(sumSq / monoSamples.Length);
        float zcrNorm = (float)Math.Clamp(zcrCrossings / (double)monoSamples.Length * 4.0, 0.0, 1.0);

        int frameCount = 1 + (monoSamples.Length - FftSize) / HopSize;
        var real = new float[FftSize];
        var imag = new float[FftSize];
        var prevMag = new float[HalfBins];
        var frameRmsDb = new List<float>(frameCount);
        var fluxSeries = new List<float>(frameCount);

        double nyquist = sampleRate * 0.5;
        double binHz = sampleRate / (double)FftSize;

        double centroidSum = 0, rolloffSum = 0;
        double lowSum = 0, midSum = 0, highSum = 0;
        int activeFrames = 0, silentFrames = 0;
        Span<float> mags = stackalloc float[HalfBins];

        for (int f = 0; f < frameCount; f++)
        {
            int start = f * HopSize;
            double frameSq = 0;
            for (int n = 0; n < FftSize; n++)
            {
                float s = monoSamples[start + n];
                frameSq += s * (double)s;
                real[n] = s * HannWindow[n];
                imag[n] = 0f;
            }

            double rms = Math.Sqrt(frameSq / FftSize);
            if (rms < 0.004)
            {
                silentFrames++;
                fluxSeries.Add(0f);
                continue;
            }

            activeFrames++;
            frameRmsDb.Add((float)(20.0 * Math.Log10(Math.Max(rms, 1e-6))));

            ComputeFftInPlace(real, imag);

            double totalMag = 0;
            double totalPow = 0;
            double weightedFreq = 0;
            double lowE = 0, midE = 0, highE = 0;
            double flux = 0;

            for (int k = 1; k < HalfBins; k++)
            {
                float mag = MathF.Sqrt(real[k] * real[k] + imag[k] * imag[k]);
                mags[k] = mag;

                double freq = k * binHz;
                double pow = mag * (double)mag;
                totalMag += mag;
                totalPow += pow;
                weightedFreq += freq * mag;

                if (freq < 250.0) lowE += pow;
                else if (freq <= 2000.0) midE += pow;
                else highE += pow;

                float diff = mag - prevMag[k];
                if (diff > 0) flux += diff;
                prevMag[k] = mag;
            }

            fluxSeries.Add((float)(flux / HalfBins));

            if (totalMag > 1e-6 && totalPow > 1e-9)
            {
                double centHz = weightedFreq / totalMag;
                centroidSum += Math.Clamp(centHz / Math.Max(1.0, nyquist), 0.0, 1.0);

                double targetPow = totalPow * 0.85;
                double accPow = 0;
                double rollHz = nyquist;
                for (int k = 1; k < HalfBins; k++)
                {
                    accPow += mags[k] * (double)mags[k];
                    if (accPow >= targetPow)
                    {
                        rollHz = k * binHz;
                        break;
                    }
                }
                rolloffSum += Math.Clamp(rollHz / Math.Max(1.0, nyquist), 0.0, 1.0);

                lowSum += lowE / totalPow;
                midSum += midE / totalPow;
                highSum += highE / totalPow;
            }
        }

        float dynamicRange = 0f;
        if (frameRmsDb.Count >= 4)
        {
            frameRmsDb.Sort();
            float p20 = frameRmsDb[(int)(frameRmsDb.Count * 0.20)];
            float p95 = frameRmsDb[Math.Min(frameRmsDb.Count - 1, (int)(frameRmsDb.Count * 0.95))];
            dynamicRange = (float)Math.Clamp((p95 - p20) / 30.0, 0.0, 1.0);
        }

        float denom = Math.Max(1, activeFrames);
        float silenceRatio = frameCount > 0 ? (float)Math.Clamp(silentFrames / (double)frameCount, 0.0, 1.0) : 1.0f;
        float rmsNorm = (float)Math.Clamp(globalRms * 2.5, 0.0, 1.0);
        float centroid = (float)(centroidSum / denom);
        float rolloff = (float)(rolloffSum / denom);
        float lowRatio = (float)(lowSum / denom);
        float midRatio = (float)(midSum / denom);
        float highRatio = (float)(highSum / denom);
        float fluxMean = fluxSeries.Count > 0
            ? (float)Math.Clamp(fluxSeries.Average() / 2.5, 0.0, 1.0)
            : 0f;

        var (bpm, tempoConf) = EstimateTempo(fluxSeries, sampleRate / (double)HopSize);

        return new TrackSonicFeatures
        {
            TrackUri = trackUri,
            FileSizeBytes = fileSizeBytes,
            LastWriteUtcTicks = lastWriteUtcTicks,
            RmsEnergy = Sanitize01(rmsNorm),
            DynamicRange = Sanitize01(dynamicRange),
            SpectralCentroid = Sanitize01(centroid),
            SpectralRolloff = Sanitize01(rolloff),
            ZeroCrossingRate = Sanitize01(zcrNorm),
            LowBandRatio = Sanitize01(lowRatio),
            MidBandRatio = Sanitize01(midRatio),
            HighBandRatio = Sanitize01(highRatio),
            TempoBpm = float.IsFinite(bpm) ? Math.Clamp(bpm, 55f, 200f) : 120f,
            TempoConfidence = Sanitize01(tempoConf),
            SpectralFlux = Sanitize01(fluxMean),
            SilenceRatio = Sanitize01(silenceRatio),
            AnalyzedUtc = DateTimeOffset.UtcNow
        };
    }

    private static (float Bpm, float Confidence) EstimateTempo(List<float> envelope, double frameRateHz)
    {
        if (envelope.Count < 48 || frameRateHz <= 0)
            return (120f, 0f);

        float mean = envelope.Average();
        var centered = new double[envelope.Count];
        double variance = 0;
        for (int i = 0; i < envelope.Count; i++)
        {
            double v = Math.Max(0.0, envelope[i] - mean);
            centered[i] = v;
            variance += v * v;
        }

        if (variance < 1e-8)
            return (120f, 0f);

        int minLag = Math.Max(2, (int)Math.Round(frameRateHz * 60.0 / 195.0));
        int maxLag = Math.Min(centered.Length / 2, (int)Math.Ceiling(frameRateHz * 60.0 / 60.0));
        if (maxLag <= minLag)
            return (120f, 0f);

        double bestScore = -1.0;
        double bestRawCorr = 0.0;
        double sumCorr = 0.0;
        int count = 0;
        int bestLag = minLag;

        for (int lag = minLag; lag <= maxLag; lag++)
        {
            double corr = 0.0;
            int limit = centered.Length - lag;
            for (int i = 0; i < limit; i++)
                corr += centered[i] * centered[i + lag];

            corr /= Math.Max(1, limit);
            double bpm = frameRateHz * 60.0 / lag;

            // Gentle perceptual prior around 115 BPM avoids arbitrary octave doubling/halving
            double logDist = Math.Log(bpm / 115.0);
            double prior = Math.Exp(-0.5 * (logDist / 0.55) * (logDist / 0.55));
            double weighted = corr * (0.65 + 0.35 * prior);

            sumCorr += corr;
            count++;

            if (weighted > bestScore)
            {
                bestScore = weighted;
                bestRawCorr = corr;
                bestLag = lag;
            }
        }

        float estimatedBpm = (float)Math.Clamp(frameRateHz * 60.0 / bestLag, 60.0, 195.0);
        double avgCorr = count > 0 ? sumCorr / count : 0.0;
        float confidence = avgCorr > 1e-9
            ? (float)Math.Clamp((bestRawCorr / avgCorr - 1.0) / 2.2, 0.0, 1.0)
            : 0f;

        return (estimatedBpm, confidence);
    }

    private static float Sanitize01(float v) => float.IsFinite(v) ? Math.Clamp(v, 0f, 1f) : 0f;

    private static float[] BuildHannWindow(int n)
    {
        var w = new float[n];
        for (int i = 0; i < n; i++)
            w[i] = (float)(0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (n - 1))));
        return w;
    }

    private static void ComputeFftInPlace(float[] real, float[] imag)
    {
        int n = real.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
                j ^= bit;
            j ^= bit;

            if (i < j)
            {
                (real[i], real[j]) = (real[j], real[i]);
                (imag[i], imag[j]) = (imag[j], imag[i]);
            }
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2.0 * Math.PI / len;
            float wlenCos = (float)Math.Cos(ang);
            float wlenSin = (float)Math.Sin(ang);

            for (int i = 0; i < n; i += len)
            {
                float wr = 1f;
                float wi = 0f;
                int half = len >> 1;
                for (int j = 0; j < half; j++)
                {
                    int even = i + j;
                    int odd = even + half;

                    float ur = real[even];
                    float ui = imag[even];
                    float vr = real[odd] * wr - imag[odd] * wi;
                    float vi = real[odd] * wi + imag[odd] * wr;

                    real[even] = ur + vr;
                    imag[even] = ui + vi;
                    real[odd] = ur - vr;
                    imag[odd] = ui - vi;

                    float nextWr = wr * wlenCos - wi * wlenSin;
                    wi = wr * wlenSin + wi * wlenCos;
                    wr = nextWr;
                }
            }
        }
    }
}
