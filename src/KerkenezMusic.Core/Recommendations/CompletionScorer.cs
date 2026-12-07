using KerkenezMusic.Core.Models;

namespace KerkenezMusic.Core.Recommendations;

public static class CompletionScorer
{
    public static CompletionEvaluation Evaluate(TrackListeningEvent ev)
    {
        long durationMs = Math.Max(0, ev.DurationMs);
        long activePlayMs = Math.Max(0, ev.ActivePlayMs);

        double timeCompletion = durationMs > 0
            ? Clamp01(activePlayMs / (double)durationMs)
            : activePlayMs >= 60_000 ? 1.0 : Clamp01(activePlayMs / 60_000.0);

        double? lyricCompletion = null;
        double effectiveCompletion = timeCompletion;
        bool lyricsFinishedBeforeSkip = false;
        bool countsAsCompleted = false;

        // 1. Lyrics-aware long-tail rule: if synced lyrics ended and user actually listened through
        //    the bulk of the lyrical portion, skipping a long instrumental outro carries zero penalty.
        if (ev.HasSyncedLyrics && ev.TotalLyricLines >= 3 && ev.LastLyricMs >= 15_000)
        {
            double lyricLineRatio = Clamp01(ev.HeardLyricLines / (double)ev.TotalLyricLines);
            double lyricTimeRatio = Clamp01(activePlayMs / (double)Math.Max(15_000, ev.LastLyricMs));
            lyricCompletion = (0.60 * lyricLineRatio) + (0.40 * lyricTimeRatio);

            bool lyricsFinished = ev.MaxPositionMs >= ev.LastLyricMs + 4_000 || ev.HeardLyricLines >= ev.TotalLyricLines;
            long minRequiredActiveMs = Math.Min(
                (long)(ev.LastLyricMs * 0.55),
                Math.Max(30_000L, (long)(durationMs * 0.45)));

            if (lyricsFinished && activePlayMs >= minRequiredActiveMs)
            {
                lyricsFinishedBeforeSkip = true;
                countsAsCompleted = true;
                effectiveCompletion = Math.Max(0.92, timeCompletion);
            }
            else
            {
                effectiveCompletion = Math.Max(timeCompletion, lyricCompletion.Value);
            }
        }

        // 2. Non-synced & instrumental completion checks
        if (!countsAsCompleted)
        {
            long minAutoEndMs = durationMs > 0
                ? Math.Min(15_000L, Math.Max(3_000L, (long)(durationMs * 0.50)))
                : 15_000L;

            if (ev.EndReason == PlaybackEndReason.Completed && activePlayMs >= minAutoEndMs)
            {
                countsAsCompleted = true;
            }
            else if (durationMs >= 240_000)
            {
                // Long non-synced/instrumental track (>=4 min): skipping within final 45s tail
                long remainingMs = Math.Max(0, durationMs - ev.MaxPositionMs);
                if (remainingMs <= 45_000 && timeCompletion >= 0.72)
                    countsAsCompleted = true;
            }

            if (!countsAsCompleted && effectiveCompletion >= 0.82)
                countsAsCompleted = true;
        }

        // 3. Early skip detection: only manual forward skips/jumps after at least 1.2s of listening
        bool isManualForwardSkip = ev.EndReason is PlaybackEndReason.ManualNext or PlaybackEndReason.ManualJump;
        long earlyThresholdMs = durationMs > 0
            ? Math.Min(20_000L, Math.Max(8_000L, (long)(durationMs * 0.25)))
            : 20_000L;

        bool isEarlySkip = isManualForwardSkip
            && !countsAsCompleted
            && activePlayMs >= 1_200
            && activePlayMs < earlyThresholdMs;

        // 4. Contextual reward delta
        double rewindBonus = Math.Min(0.40, Math.Max(0, ev.SeekBackCount) * 0.20);
        double rewardDelta;

        if (countsAsCompleted)
        {
            rewardDelta = 1.0 + rewindBonus;
        }
        else if (isEarlySkip)
        {
            rewardDelta = -0.75;
        }
        else if (ev.EndReason is PlaybackEndReason.Stopped or PlaybackEndReason.Error)
        {
            // Closing app / stopping playback should never hurt a track
            rewardDelta = effectiveCompletion >= 0.35 ? 0.25 * effectiveCompletion : 0.0;
        }
        else if (ev.EndReason == PlaybackEndReason.ManualPrevious)
        {
            rewardDelta = effectiveCompletion >= 0.35 ? 0.20 * effectiveCompletion : 0.0;
        }
        else if (effectiveCompletion >= 0.35)
        {
            rewardDelta = 0.15 + (0.45 * ((effectiveCompletion - 0.35) / 0.47)) + (rewindBonus * 0.5);
        }
        else if (activePlayMs < 1_200)
        {
            // Rapid queue click-through without listening
            rewardDelta = 0.0;
        }
        else
        {
            rewardDelta = -0.20;
        }

        return new CompletionEvaluation
        {
            TimeCompletionRatio = timeCompletion,
            LyricCompletionRatio = lyricCompletion,
            EffectiveCompletion = effectiveCompletion,
            LyricsFinishedBeforeSkip = lyricsFinishedBeforeSkip,
            CountsAsCompleted = countsAsCompleted,
            IsEarlySkip = isEarlySkip,
            RewardDelta = rewardDelta
        };
    }

    private static double Clamp01(double value) => Math.Clamp(value, 0.0, 1.0);
}
