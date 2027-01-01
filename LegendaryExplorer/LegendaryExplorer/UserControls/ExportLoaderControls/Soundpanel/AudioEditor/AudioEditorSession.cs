using System;
using System.Collections.Generic;
using System.Linq;

namespace LegendaryExplorer.UserControls.ExportLoaderControls.Soundpanel.AudioEditor;

public enum InsertSilencePosition
{
    AtPlayhead,
    AtStart,
    AtEnd
}

/// <summary>Represents a single clip segment created by split markers.</summary>
public readonly record struct AudioClipRegion(
    int Index,
    int StartFrame,
    int EndFrame,
    double StartSeconds,
    double EndSeconds)
{
    public int FrameCount => Math.Max(0, EndFrame - StartFrame);
    public double DurationSeconds => Math.Max(0.0, EndSeconds - StartSeconds);
}

/// <summary>
/// Manages audio editor state, selection, playhead, split markers/clips, clipboard, and bounded undo/redo history.
/// </summary>
public sealed class AudioEditorSession
{
    private const int MaxUndoSteps = 40;
    private const long MaxUndoMemoryBytes = 160L * 1024 * 1024;

    private sealed record Snapshot(
        AudioEditorBuffer Buffer,
        int[] SplitFrames,
        int PlayheadFrame,
        int SelectionStartFrame,
        int SelectionEndFrame,
        string ActionName);

    private readonly List<Snapshot> _undoStack = new();
    private readonly List<Snapshot> _redoStack = new();
    private readonly List<int> _splitFrames = new();

    private AudioEditorBuffer _appliedBaseline;

    public AudioEditorBuffer OriginalBuffer { get; private set; }
    public AudioEditorBuffer CurrentBuffer { get; private set; }
    public AudioEditorBuffer ClipboardBuffer { get; private set; }

    public int PlayheadFrame { get; private set; }
    public int SelectionStartFrame { get; private set; }
    public int SelectionEndFrame { get; private set; }

    public bool HasAudio => CurrentBuffer != null;
    public bool HasSelection => HasAudio && SelectionEndFrame > SelectionStartFrame;
    public bool HasClipboard => ClipboardBuffer is { FrameCount: > 0 };
    public bool HasSplits => _splitFrames.Count > 0;
    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public bool IsModified => HasAudio && !ReferenceEquals(CurrentBuffer, _appliedBaseline);
    public bool DiffersFromOriginal => HasAudio && !ReferenceEquals(CurrentBuffer, OriginalBuffer);

    public string UndoDescription => _undoStack.Count > 0 ? $"Undo {_undoStack[^1].ActionName}" : "Undo";
    public string RedoDescription => _redoStack.Count > 0 ? $"Redo {_redoStack[^1].ActionName}" : "Redo";
    public IReadOnlyList<int> SplitFrames => _splitFrames;

    public event Action StateChanged;

    public void Load(AudioEditorBuffer buffer)
    {
        OriginalBuffer = buffer;
        CurrentBuffer = buffer;
        _appliedBaseline = buffer;
        _undoStack.Clear();
        _redoStack.Clear();
        _splitFrames.Clear();
        PlayheadFrame = 0;
        SelectionStartFrame = 0;
        SelectionEndFrame = 0;
        StateChanged?.Invoke();
    }

    public void Clear()
    {
        OriginalBuffer = null;
        CurrentBuffer = null;
        _appliedBaseline = null;
        _undoStack.Clear();
        _redoStack.Clear();
        _splitFrames.Clear();
        PlayheadFrame = 0;
        SelectionStartFrame = 0;
        SelectionEndFrame = 0;
        StateChanged?.Invoke();
    }

    public void MarkApplied()
    {
        _appliedBaseline = CurrentBuffer;
        StateChanged?.Invoke();
    }

    public void SetPlayheadFrame(int frame)
    {
        if (!HasAudio) return;
        int clamped = Math.Clamp(frame, 0, CurrentBuffer.FrameCount);
        if (clamped == PlayheadFrame) return;
        PlayheadFrame = clamped;
        StateChanged?.Invoke();
    }

    public void SetSelectionFrames(int startFrame, int endFrame)
    {
        if (!HasAudio) return;
        int s = Math.Clamp(startFrame, 0, CurrentBuffer.FrameCount);
        int e = Math.Clamp(endFrame, 0, CurrentBuffer.FrameCount);
        if (e < s) (s, e) = (e, s);
        if (s == SelectionStartFrame && e == SelectionEndFrame) return;
        SelectionStartFrame = s;
        SelectionEndFrame = e;
        if (e > s)
        {
            PlayheadFrame = s;
        }
        StateChanged?.Invoke();
    }

    public void ClearSelection()
    {
        if (SelectionStartFrame == 0 && SelectionEndFrame == 0) return;
        SelectionStartFrame = 0;
        SelectionEndFrame = 0;
        StateChanged?.Invoke();
    }

    public void SelectAll()
    {
        if (!HasAudio || CurrentBuffer.FrameCount == 0) return;
        SelectionStartFrame = 0;
        SelectionEndFrame = CurrentBuffer.FrameCount;
        PlayheadFrame = 0;
        StateChanged?.Invoke();
    }

    public IReadOnlyList<AudioClipRegion> GetClips()
    {
        if (!HasAudio || CurrentBuffer.FrameCount == 0) return [];
        var clips = new List<AudioClipRegion>(_splitFrames.Count + 1);
        int start = 0;
        int index = 1;
        foreach (int split in _splitFrames)
        {
            if (split > start && split < CurrentBuffer.FrameCount)
            {
                clips.Add(new AudioClipRegion(
                    index++,
                    start,
                    split,
                    CurrentBuffer.FrameToSeconds(start),
                    CurrentBuffer.FrameToSeconds(split)));
                start = split;
            }
        }
        clips.Add(new AudioClipRegion(
            index,
            start,
            CurrentBuffer.FrameCount,
            CurrentBuffer.FrameToSeconds(start),
            CurrentBuffer.FrameToSeconds(CurrentBuffer.FrameCount)));
        return clips;
    }

    public AudioClipRegion? GetClipAtFrame(int frame)
    {
        var clips = GetClips();
        if (clips.Count == 0) return null;
        int clamped = Math.Clamp(frame, 0, CurrentBuffer.FrameCount);
        foreach (var clip in clips)
        {
            if (clamped >= clip.StartFrame && clamped < clip.EndFrame)
                return clip;
        }
        return clips[^1];
    }

    public void SelectClip(int clipIndex)
    {
        var clips = GetClips();
        if (clipIndex < 1 || clipIndex > clips.Count) return;
        var clip = clips[clipIndex - 1];
        SetSelectionFrames(clip.StartFrame, clip.EndFrame);
    }

    public bool ReplaceAudioFromExternal(AudioEditorBuffer newBuffer, string actionName = "Load External Audio")
    {
        if (newBuffer == null || newBuffer.FrameCount == 0) return false;
        if (HasAudio)
        {
            PushUndo(actionName);
        }
        else
        {
            OriginalBuffer = newBuffer;
            _appliedBaseline = null;
        }
        CurrentBuffer = newBuffer;
        _splitFrames.Clear();
        PlayheadFrame = 0;
        SelectionStartFrame = 0;
        SelectionEndFrame = 0;
        StateChanged?.Invoke();
        return true;
    }

    public bool DeleteSelection()
    {
        if (!HasSelection) return false;
        int start = SelectionStartFrame;
        int end = SelectionEndFrame;
        int removed = end - start;
        if (removed >= CurrentBuffer.FrameCount) return false; // Keep non-empty audio

        PushUndo("Delete Selection");
        CurrentBuffer = CurrentBuffer.DeleteRange(start, end);
        AdjustSplitsAfterDelete(start, end);
        PlayheadFrame = Math.Clamp(start, 0, CurrentBuffer.FrameCount);
        SelectionStartFrame = 0;
        SelectionEndFrame = 0;
        StateChanged?.Invoke();
        return true;
    }

    public bool CutSelection()
    {
        if (!HasSelection) return false;
        int start = SelectionStartFrame;
        int end = SelectionEndFrame;
        if (end - start >= CurrentBuffer.FrameCount) return false;

        ClipboardBuffer = CurrentBuffer.ExtractRange(start, end);
        PushUndo("Cut Selection");
        CurrentBuffer = CurrentBuffer.DeleteRange(start, end);
        AdjustSplitsAfterDelete(start, end);
        PlayheadFrame = Math.Clamp(start, 0, CurrentBuffer.FrameCount);
        SelectionStartFrame = 0;
        SelectionEndFrame = 0;
        StateChanged?.Invoke();
        return true;
    }

    public bool CopySelection()
    {
        if (!HasSelection) return false;
        ClipboardBuffer = CurrentBuffer.ExtractRange(SelectionStartFrame, SelectionEndFrame);
        StateChanged?.Invoke();
        return true;
    }

    public bool Paste()
    {
        if (!HasAudio || !HasClipboard) return false;
        PushUndo("Paste");
        if (HasSelection)
        {
            int start = SelectionStartFrame;
            int end = SelectionEndFrame;
            int oldFrames = CurrentBuffer.FrameCount;
            CurrentBuffer = CurrentBuffer.ReplaceRange(start, end, ClipboardBuffer);
            int insertedFrames = CurrentBuffer.FrameCount - (oldFrames - (end - start));
            AdjustSplitsAfterDelete(start, end);
            AdjustSplitsAfterInsert(start, insertedFrames);
            SelectionStartFrame = start;
            SelectionEndFrame = Math.Clamp(start + insertedFrames, 0, CurrentBuffer.FrameCount);
            PlayheadFrame = SelectionStartFrame;
        }
        else
        {
            int pos = PlayheadFrame;
            int oldFrames = CurrentBuffer.FrameCount;
            CurrentBuffer = CurrentBuffer.InsertBuffer(pos, ClipboardBuffer);
            int insertedFrames = CurrentBuffer.FrameCount - oldFrames;
            AdjustSplitsAfterInsert(pos, insertedFrames);
            SelectionStartFrame = pos;
            SelectionEndFrame = Math.Clamp(pos + insertedFrames, 0, CurrentBuffer.FrameCount);
            PlayheadFrame = pos;
        }
        StateChanged?.Invoke();
        return true;
    }

    public bool KeepSelection()
    {
        if (!HasSelection) return false;
        int start = SelectionStartFrame;
        int end = SelectionEndFrame;
        if (start == 0 && end == CurrentBuffer.FrameCount) return false;

        PushUndo("Keep Selection");
        CurrentBuffer = CurrentBuffer.KeepRange(start, end);
        AdjustSplitsAfterKeep(start, end);
        PlayheadFrame = 0;
        SelectionStartFrame = 0;
        SelectionEndFrame = 0;
        StateChanged?.Invoke();
        return true;
    }

    public bool SilenceSelection()
    {
        if (!HasSelection) return false;
        PushUndo("Silence Selection");
        CurrentBuffer = CurrentBuffer.SilenceRange(SelectionStartFrame, SelectionEndFrame);
        StateChanged?.Invoke();
        return true;
    }

    public bool TrimBeforePlayhead()
    {
        if (!HasAudio || PlayheadFrame <= 0 || PlayheadFrame >= CurrentBuffer.FrameCount) return false;
        int cutPoint = PlayheadFrame;
        PushUndo("Trim Start");
        CurrentBuffer = CurrentBuffer.KeepRange(cutPoint, CurrentBuffer.FrameCount);
        AdjustSplitsAfterKeep(cutPoint, cutPoint + CurrentBuffer.FrameCount);
        PlayheadFrame = 0;
        SelectionStartFrame = 0;
        SelectionEndFrame = 0;
        StateChanged?.Invoke();
        return true;
    }

    public bool TrimAfterPlayhead()
    {
        if (!HasAudio || PlayheadFrame <= 0 || PlayheadFrame >= CurrentBuffer.FrameCount) return false;
        int cutPoint = PlayheadFrame;
        PushUndo("Trim End");
        CurrentBuffer = CurrentBuffer.KeepRange(0, cutPoint);
        AdjustSplitsAfterKeep(0, cutPoint);
        PlayheadFrame = Math.Min(PlayheadFrame, CurrentBuffer.FrameCount);
        SelectionStartFrame = 0;
        SelectionEndFrame = 0;
        StateChanged?.Invoke();
        return true;
    }

    public bool TrimSilence(double thresholdDb = -40.0, double padSeconds = 0.02)
    {
        if (!HasAudio) return false;
        var (start, end, hasAudio) = CurrentBuffer.DetectNonSilentBounds(thresholdDb, padSeconds);
        if (!hasAudio || (start == 0 && end == CurrentBuffer.FrameCount)) return false;

        PushUndo($"Trim Silence ({thresholdDb:0} dB)");
        CurrentBuffer = CurrentBuffer.ExtractRange(start, end);
        AdjustSplitsAfterKeep(start, end);
        PlayheadFrame = 0;
        SelectionStartFrame = 0;
        SelectionEndFrame = 0;
        StateChanged?.Invoke();
        return true;
    }

    public bool InsertSilence(double durationSeconds, InsertSilencePosition position = InsertSilencePosition.AtPlayhead)
    {
        if (!HasAudio || durationSeconds <= 0) return false;
        int silenceFrames = (int)Math.Round(durationSeconds * CurrentBuffer.SampleRate);
        if (silenceFrames <= 0) return false;

        int insertAt = position switch
        {
            InsertSilencePosition.AtStart => 0,
            InsertSilencePosition.AtEnd => CurrentBuffer.FrameCount,
            _ => PlayheadFrame
        };

        PushUndo($"Insert Silence ({durationSeconds:0.##}s)");
        CurrentBuffer = CurrentBuffer.InsertSilenceFrames(insertAt, silenceFrames);
        AdjustSplitsAfterInsert(insertAt, silenceFrames);
        SelectionStartFrame = insertAt;
        SelectionEndFrame = insertAt + silenceFrames;
        PlayheadFrame = insertAt;
        StateChanged?.Invoke();
        return true;
    }

    public bool AdjustVolume(double gainDb)
    {
        if (!HasAudio || Math.Abs(gainDb) < 0.01) return false;
        (int start, int end) = GetTargetRange();
        if (end <= start) return false;

        string sign = gainDb > 0 ? "+" : string.Empty;
        PushUndo($"Volume ({sign}{gainDb:0.#} dB)");
        CurrentBuffer = CurrentBuffer.AdjustVolume(start, end, gainDb);
        StateChanged?.Invoke();
        return true;
    }

    public bool Normalize(double targetPeakDb = -1.0)
    {
        if (!HasAudio) return false;
        (int start, int end) = GetTargetRange();
        if (end <= start) return false;

        var normalized = CurrentBuffer.Normalize(start, end, targetPeakDb);
        if (ReferenceEquals(normalized, CurrentBuffer)) return false;

        PushUndo($"Normalize ({targetPeakDb:0.#} dB)");
        CurrentBuffer = normalized;
        StateChanged?.Invoke();
        return true;
    }

    public bool FadeIn(double defaultDurationSeconds = 0.5)
    {
        if (!HasAudio || CurrentBuffer.FrameCount <= 1) return false;
        int start, end;
        if (HasSelection)
        {
            start = SelectionStartFrame;
            end = SelectionEndFrame;
        }
        else
        {
            start = 0;
            int defaultFrames = CurrentBuffer.SecondsToFrame(defaultDurationSeconds);
            end = Math.Clamp(defaultFrames, 2, Math.Max(2, CurrentBuffer.FrameCount / 2));
            if (CurrentBuffer.FrameCount < end) end = CurrentBuffer.FrameCount;
        }
        if (end - start <= 1) return false;

        PushUndo("Fade In");
        CurrentBuffer = CurrentBuffer.FadeIn(start, end);
        StateChanged?.Invoke();
        return true;
    }

    public bool FadeOut(double defaultDurationSeconds = 0.5)
    {
        if (!HasAudio || CurrentBuffer.FrameCount <= 1) return false;
        int start, end;
        if (HasSelection)
        {
            start = SelectionStartFrame;
            end = SelectionEndFrame;
        }
        else
        {
            end = CurrentBuffer.FrameCount;
            int defaultFrames = CurrentBuffer.SecondsToFrame(defaultDurationSeconds);
            int length = Math.Clamp(defaultFrames, 2, Math.Max(2, CurrentBuffer.FrameCount / 2));
            start = Math.Max(0, end - length);
        }
        if (end - start <= 1) return false;

        PushUndo("Fade Out");
        CurrentBuffer = CurrentBuffer.FadeOut(start, end);
        StateChanged?.Invoke();
        return true;
    }

    public bool ChangeSpeed(double speedFactor, bool preservePitch = true)
    {
        if (!HasAudio || CurrentBuffer.FrameCount <= 1) return false;
        double clamped = Math.Clamp(speedFactor, 0.25, 4.0);
        if (Math.Abs(clamped - 1.0) < 1e-3) return false;

        (int start, int end) = GetTargetRange();
        int oldRegionFrames = end - start;
        if (oldRegionFrames <= 1) return false;

        bool hadSelection = HasSelection;
        string modeSuffix = preservePitch ? string.Empty : " (pitch)";
        PushUndo($"Speed {clamped:0.##}x{modeSuffix}");

        int oldTotalFrames = CurrentBuffer.FrameCount;
        CurrentBuffer = CurrentBuffer.ChangeSpeed(start, end, clamped, preservePitch);
        int newRegionFrames = CurrentBuffer.FrameCount - (oldTotalFrames - oldRegionFrames);

        AdjustSplitsAfterSpeedChange(start, end, newRegionFrames);

        if (hadSelection)
        {
            SelectionStartFrame = start;
            SelectionEndFrame = Math.Clamp(start + newRegionFrames, start, CurrentBuffer.FrameCount);
            PlayheadFrame = SelectionStartFrame;
        }
        else
        {
            PlayheadFrame = Math.Clamp((int)Math.Round(PlayheadFrame / clamped), 0, CurrentBuffer.FrameCount);
        }

        StateChanged?.Invoke();
        return true;
    }

    public bool ShiftPitch(double semitones, bool preserveDuration = true)
    {
        if (!HasAudio || CurrentBuffer.FrameCount <= 1) return false;
        double clamped = Math.Clamp(semitones, -12.0, 12.0);
        if (Math.Abs(clamped) < 0.01) return false;

        (int start, int end) = GetTargetRange();
        int oldRegionFrames = end - start;
        if (oldRegionFrames <= 1) return false;

        bool hadSelection = HasSelection;
        string sign = clamped > 0 ? "+" : string.Empty;
        string modeSuffix = preserveDuration ? string.Empty : " (varispeed)";
        PushUndo($"Pitch {sign}{clamped:0.#} st{modeSuffix}");

        int oldTotalFrames = CurrentBuffer.FrameCount;
        CurrentBuffer = CurrentBuffer.ShiftPitch(start, end, clamped, preserveDuration);

        if (!preserveDuration)
        {
            int newRegionFrames = CurrentBuffer.FrameCount - (oldTotalFrames - oldRegionFrames);
            AdjustSplitsAfterSpeedChange(start, end, newRegionFrames);
            if (hadSelection)
            {
                SelectionStartFrame = start;
                SelectionEndFrame = Math.Clamp(start + newRegionFrames, start, CurrentBuffer.FrameCount);
                PlayheadFrame = SelectionStartFrame;
            }
            else
            {
                double pitchFactor = Math.Pow(2.0, clamped / 12.0);
                PlayheadFrame = Math.Clamp((int)Math.Round(PlayheadFrame / pitchFactor), 0, CurrentBuffer.FrameCount);
            }
        }

        StateChanged?.Invoke();
        return true;
    }

    public bool ApplySpeciesFilter(SpeciesVoiceFilterSettings settings, bool selectionOnly = true, AudioEditorBuffer preRendered = null)
    {
        if (!HasAudio || settings == null || CurrentBuffer.FrameCount <= 1) return false;
        (int start, int end) = selectionOnly && HasSelection
            ? (SelectionStartFrame, SelectionEndFrame)
            : (0, CurrentBuffer.FrameCount);
        if (end - start <= 1) return false;

        var filtered = preRendered ?? SpeciesVoiceFilters.Apply(CurrentBuffer, start, end, settings);
        if (ReferenceEquals(filtered, CurrentBuffer)) return false;

        string name = SpeciesVoiceFilters.GetPreset(settings.Preset).DisplayName;
        PushUndo($"{name} Filter");
        CurrentBuffer = filtered;
        StateChanged?.Invoke();
        return true;
    }

    public bool AddSplit(int frame)
    {
        if (!HasAudio) return false;
        if (frame <= 0 || frame >= CurrentBuffer.FrameCount) return false;
        if (_splitFrames.Contains(frame)) return false;

        PushUndo("Split");
        _splitFrames.Add(frame);
        _splitFrames.Sort();
        StateChanged?.Invoke();
        return true;
    }

    public bool SplitAtPlayheadOrSelection()
    {
        if (!HasAudio) return false;
        if (HasSelection)
        {
            bool addStart = SelectionStartFrame > 0 && SelectionStartFrame < CurrentBuffer.FrameCount && !_splitFrames.Contains(SelectionStartFrame);
            bool addEnd = SelectionEndFrame > 0 && SelectionEndFrame < CurrentBuffer.FrameCount && !_splitFrames.Contains(SelectionEndFrame);
            if (!addStart && !addEnd) return false;

            PushUndo("Split Selection");
            if (addStart) _splitFrames.Add(SelectionStartFrame);
            if (addEnd) _splitFrames.Add(SelectionEndFrame);
            _splitFrames.Sort();
            StateChanged?.Invoke();
            return true;
        }
        return AddSplit(PlayheadFrame);
    }

    public bool RemoveSplit(int frame)
    {
        if (!_splitFrames.Contains(frame)) return false;
        PushUndo("Remove Split");
        _splitFrames.Remove(frame);
        StateChanged?.Invoke();
        return true;
    }

    public bool MoveSplit(int oldFrame, int newFrame)
    {
        if (!HasAudio) return false;
        int index = _splitFrames.IndexOf(oldFrame);
        if (index < 0) return false;
        int clamped = Math.Clamp(newFrame, 1, CurrentBuffer.FrameCount - 1);
        if (clamped == oldFrame || _splitFrames.Contains(clamped)) return false;

        PushUndo("Move Split");
        _splitFrames[index] = clamped;
        _splitFrames.Sort();
        StateChanged?.Invoke();
        return true;
    }

    public bool ClearSplits()
    {
        if (_splitFrames.Count == 0) return false;
        PushUndo("Clear Splits");
        _splitFrames.Clear();
        StateChanged?.Invoke();
        return true;
    }

    public bool KeepClipAtPlayhead()
    {
        var clip = GetClipAtFrame(PlayheadFrame);
        if (clip == null || (clip.Value.StartFrame == 0 && clip.Value.EndFrame == CurrentBuffer.FrameCount))
            return false;

        PushUndo($"Keep Clip {clip.Value.Index}");
        CurrentBuffer = CurrentBuffer.ExtractRange(clip.Value.StartFrame, clip.Value.EndFrame);
        _splitFrames.Clear();
        PlayheadFrame = 0;
        SelectionStartFrame = 0;
        SelectionEndFrame = 0;
        StateChanged?.Invoke();
        return true;
    }

    public bool RevertToOriginal()
    {
        if (!HasAudio || OriginalBuffer == null) return false;
        if (ReferenceEquals(CurrentBuffer, OriginalBuffer) && _splitFrames.Count == 0) return false;

        PushUndo("Revert to Original");
        CurrentBuffer = OriginalBuffer;
        _splitFrames.Clear();
        PlayheadFrame = 0;
        SelectionStartFrame = 0;
        SelectionEndFrame = 0;
        StateChanged?.Invoke();
        return true;
    }

    public bool Undo()
    {
        if (_undoStack.Count == 0) return false;
        var prev = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        _redoStack.Add(CaptureSnapshot(prev.ActionName));
        RestoreSnapshot(prev);
        StateChanged?.Invoke();
        return true;
    }

    public bool Redo()
    {
        if (_redoStack.Count == 0) return false;
        var next = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        _undoStack.Add(CaptureSnapshot(next.ActionName));
        RestoreSnapshot(next);
        StateChanged?.Invoke();
        return true;
    }

    private (int Start, int End) GetTargetRange() =>
        HasSelection ? (SelectionStartFrame, SelectionEndFrame) : (0, CurrentBuffer.FrameCount);

    private Snapshot CaptureSnapshot(string actionName) =>
        new(CurrentBuffer, _splitFrames.ToArray(), PlayheadFrame, SelectionStartFrame, SelectionEndFrame, actionName);

    private void RestoreSnapshot(Snapshot s)
    {
        CurrentBuffer = s.Buffer;
        _splitFrames.Clear();
        _splitFrames.AddRange(s.SplitFrames);
        PlayheadFrame = Math.Clamp(s.PlayheadFrame, 0, CurrentBuffer.FrameCount);
        SelectionStartFrame = Math.Clamp(s.SelectionStartFrame, 0, CurrentBuffer.FrameCount);
        SelectionEndFrame = Math.Clamp(s.SelectionEndFrame, SelectionStartFrame, CurrentBuffer.FrameCount);
    }

    private void PushUndo(string actionName)
    {
        _undoStack.Add(CaptureSnapshot(actionName));
        _redoStack.Clear();
        EnforceUndoBudget();
    }

    private void EnforceUndoBudget()
    {
        while (_undoStack.Count > MaxUndoSteps)
        {
            _undoStack.RemoveAt(0);
        }

        // Count unique buffer instances so split-only snapshots don't double-count memory.
        while (_undoStack.Count > 1)
        {
            long bytes = _undoStack.Select(s => s.Buffer).Distinct().Sum(b => b.ApproximateByteSize);
            if (bytes <= MaxUndoMemoryBytes) break;
            _undoStack.RemoveAt(0);
        }
    }

    private void AdjustSplitsAfterDelete(int start, int end)
    {
        int removed = end - start;
        var updated = new List<int>();
        foreach (int split in _splitFrames)
        {
            if (split < start)
                updated.Add(split);
            else if (split > end)
                updated.Add(split - removed);
        }
        ReplaceSplits(updated);
    }

    private void AdjustSplitsAfterKeep(int start, int end)
    {
        var updated = new List<int>();
        foreach (int split in _splitFrames)
        {
            if (split > start && split < end)
                updated.Add(split - start);
        }
        ReplaceSplits(updated);
    }

    private void AdjustSplitsAfterInsert(int insertAt, int insertedFrames)
    {
        var updated = new List<int>();
        foreach (int split in _splitFrames)
        {
            updated.Add(split >= insertAt ? split + insertedFrames : split);
        }
        ReplaceSplits(updated);
    }

    private void AdjustSplitsAfterSpeedChange(int start, int end, int newRegionFrames)
    {
        int oldRegionFrames = Math.Max(1, end - start);
        int delta = newRegionFrames - oldRegionFrames;
        var updated = new List<int>();
        foreach (int split in _splitFrames)
        {
            if (split <= start)
            {
                updated.Add(split);
            }
            else if (split < end)
            {
                double frac = (double)(split - start) / oldRegionFrames;
                updated.Add(start + (int)Math.Round(frac * newRegionFrames));
            }
            else
            {
                updated.Add(split + delta);
            }
        }
        ReplaceSplits(updated);
    }

    private void ReplaceSplits(List<int> updated)
    {
        _splitFrames.Clear();
        foreach (int s in updated.Distinct().OrderBy(x => x))
        {
            if (s > 0 && s < CurrentBuffer.FrameCount)
                _splitFrames.Add(s);
        }
    }
}
