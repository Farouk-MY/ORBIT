using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Orbit.P005.Recorder;

namespace Orbit.P005.Studio;

public partial class MainWindow : Window
{
    private enum StudioState
    {
        Idle,
        Countdown,
        Recording,
        Review,
        Completed
    }

    private readonly SessionStore _store;
    private readonly PendingTakeStateController _pendingTake = new();
    private readonly bool _isPreviewMode;
    private readonly DispatcherTimer _countdownTimer;

    private List<PromptItem> _queue = [];
    private PromptItem? _currentPrompt;
    private StudioState _state = StudioState.Idle;
    private int _countdownSecondsLeft;
    private double _lastEffectiveThresholdDbfs = -38.0;
    private bool _isPlayingBack;
    private bool _isClosing;
    private string _activeLangFilter = "All";
    private string _activeEnvFilter = "All";
    private bool _suppressContextEvents;

    private CancellationTokenSource? _sessionAbortCts;
    private CancellationTokenSource? _manualStopCts;
    private CancellationTokenSource? _playbackCts;
    private TaskCompletionSource? _startRecordingTcs;
    private Task<CaptureResult>? _activeCaptureTask;
    private SileroVadEngine? _sileroVad;
    private bool _filtersInitialized;

    public MainWindow(string experimentDir, string outputRoot, string speakerId, bool isPreviewMode)
    {
        InitializeComponent();

        _isPreviewMode = isPreviewMode;
        _store = new SessionStore(experimentDir, outputRoot, speakerId);
        StoragePathText.Text = $"Local: {_store.OutputRoot}  |  Speaker: {_store.SpeakerId}";

        _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _countdownTimer.Tick += CountdownTimer_Tick;

        InitializeFilters();
        if (!isPreviewMode)
        {
            PopulateMicrophones();
        }
        else
        {
            PreviewModeBadge.Visibility = Visibility.Visible;
            MicComboBox.Items.Add("Preview mode — microphone inactive");
            MicComboBox.SelectedIndex = 0;
        }

        _filtersInitialized = true;
        RefreshProgressUi();
        if (_store.HasPendingManualReviewTransactions || _store.ManifestReport.HasTrailingCorruption || _store.ManifestReport.HasMidFileCorruption)
        {
            ShowError("Store integrity warning: unresolved recovery/manifest diagnostics detected. Recording/accept blocked until reviewed.");
        }
        ReloadQueueAndShowFirst();
    }

    private void InitializeFilters()
    {
        SpeakerComboBox.Items.Clear();
        foreach (string spk in _store.GetKnownSpeakers())
        {
            SpeakerComboBox.Items.Add(spk);
        }
        SpeakerComboBox.Text = _store.CanonicalSpeakerId;

        LangFilterBox.Items.Clear();
        foreach (string lang in new[] { "All", "ar-TN", "mix-TN-FR-EN", "fr-FR", "en-US", "ar-MSA" })
        {
            LangFilterBox.Items.Add(lang);
        }
        LangFilterBox.SelectedIndex = 0;

        EnvFilterBox.Items.Clear();
        foreach (string env in new[] { "All", "Quiet", "Noisy" })
        {
            EnvFilterBox.Items.Add(env);
        }
        EnvFilterBox.SelectedIndex = 0;
    }

    private void PopulateMicrophones()
    {
        try
        {
            MicComboBox.Items.Clear();
            List<AudioDeviceSummary> devices = AudioCaptureEngine.ListCaptureDevices();
            int defaultIdx = 0;
            for (int i = 0; i < devices.Count; i++)
            {
                AudioDeviceSummary d = devices[i];
                string tag = d.IsDefaultMultimedia ? " [Default]" : string.Empty;
                string bt = d.IsBluetoothSuspected ? " [BT Warning]" : string.Empty;
                MicComboBox.Items.Add(new ComboBoxItem
                {
                    Content = $"[{d.Index}] {d.FriendlyName}{tag}{bt}",
                    Tag = d
                });
                if (d.IsDefaultMultimedia) defaultIdx = i;
            }
            if (MicComboBox.Items.Count > 0)
            {
                MicComboBox.SelectedIndex = defaultIdx;
            }
        }
        catch (Exception ex)
        {
            ShowError($"Microphone enumeration failed: {ex.Message}");
        }
    }

    private int? GetSelectedDeviceIndex()
    {
        if (MicComboBox.SelectedItem is ComboBoxItem item && item.Tag is AudioDeviceSummary dev)
        {
            return dev.Index;
        }
        return null;
    }

    private VadSettings ReadVadSettings()
    {
        double speech = SpeechThreshSlider.Value;
        double silenceSec = SilenceDurSlider.Value;
        double minDurSec = MinDurSlider.Value;
        double maxDurSec = MaxDurSlider.Value;
        return new VadSettings(
            SpeechThresholdDbfs: speech,
            SilenceHysteresisDb: 7.0,
            SilenceDurationMs: silenceSec * 1000.0,
            MinSpeechDurationMs: 450.0,
            MinRecordingMs: minDurSec * 1000.0,
            MaxRecordingMs: maxDurSec * 1000.0,
            PreRollMs: 250.0,
            NoiseFloorMarginDb: 8.0,
            AdaptiveNoiseFloor: AdaptiveNoiseCheck.IsChecked == true);
    }

    private void RefreshProgressUi()
    {
        int accepted = _store.AcceptedCount;
        int total = _store.TotalPrompts;
        GlobalProgressText.Text = $"{accepted} / {total}";
        double frac = total > 0 ? Math.Clamp((double)accepted / total, 0.0, 1.0) : 0.0;
        GlobalProgressFill.Width = Math.Round(210.0 * frac);
        SessionStatsText.Text = $"Rej: {_store.RejectedCount} · Skip: {_store.SkippedCount}";

        LanguagePillsPanel.Children.Clear();
        foreach (LanguageProgress lp in _store.GetLanguageProgress())
        {
            bool complete = lp.Done >= lp.Total;
            var pill = new Border
            {
                Background = new SolidColorBrush(complete ? Color.FromRgb(6, 78, 59) : Color.FromRgb(17, 24, 39)),
                BorderBrush = new SolidColorBrush(complete ? Color.FromRgb(16, 185, 129) : Color.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 8, 4)
            };

            var stack = new StackPanel { Orientation = Orientation.Horizontal };
            stack.Children.Add(new TextBlock
            {
                Text = lp.Language,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                Margin = new Thickness(0, 0, 6, 0)
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"{lp.Done}/{lp.Total}",
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(complete ? Color.FromRgb(110, 231, 183) : Color.FromRgb(56, 189, 248))
            });
            pill.Child = stack;
            LanguagePillsPanel.Children.Add(pill);
        }
    }

    private void ReloadQueueAndShowFirst()
    {
        if (!_pendingTake.TryAuthorizeContextSwitch(out string lockReason))
        {
            ShowError(lockReason);
            return;
        }

        string? lang = LangFilterBox.SelectedItem as string;
        string? env = EnvFilterBox.SelectedItem as string;
        _activeLangFilter = string.IsNullOrEmpty(lang) ? "All" : lang;
        _activeEnvFilter = string.IsNullOrEmpty(env) ? "All" : env;
        _queue = _store.GetPendingQueue(_activeLangFilter, _activeEnvFilter);

        if (_queue.Count == 0)
        {
            _currentPrompt = null;
            _pendingTake.SetIdleOrCompleted(StudioLifecyclePhase.Completed);
            SetState(StudioState.Completed);
            PromptIdText.Text = "DONE";
            PromptLangText.Text = "All queued prompts recorded";
            PromptEnvText.Text = "COMPLETE";
            PromptModeText.Text = "—";
            PromptTextBlock.FlowDirection = FlowDirection.LeftToRight;
            PromptTextBlock.Text = "All prompts in the current filter are accepted. Pause & Exit when ready.";
            HintCard.Visibility = Visibility.Collapsed;
            NoisyAlertBanner.Visibility = Visibility.Collapsed;
            OrphanAlertBanner.Visibility = Visibility.Collapsed;
            QueueCounterText.Text = "0 remaining";
            return;
        }

        ShowPrompt(_queue[0]);
    }

    private void ShowPrompt(PromptItem item)
    {
        if (!_pendingTake.CanShowPrompt(_store.CanonicalSpeakerId, item.Id, out string lockReason))
        {
            ShowError(lockReason);
            return;
        }

        _currentPrompt = item;
        ClearError();

        PromptIdText.Text = item.Id;
        PromptLangText.Text = BidiTextHelper.GetLanguageDisplayName(item.Language);
        PromptEnvText.Text = item.Environment.ToUpperInvariant();
        PromptModeText.Text = item.WakeMode;

        bool isNoisy = string.Equals(item.Environment, "noisy", StringComparison.OrdinalIgnoreCase);
        PromptEnvBadge.Background = new SolidColorBrush(isNoisy ? Color.FromRgb(120, 53, 15) : Color.FromRgb(6, 78, 59));
        PromptEnvText.Foreground = new SolidColorBrush(isNoisy ? Color.FromRgb(253, 230, 138) : Color.FromRgb(167, 243, 208));
        NoisyAlertBanner.Visibility = isNoisy ? Visibility.Visible : Visibility.Collapsed;

        bool hasOrphan = _store.HasUnacceptedExistingFile(item);
        OrphanAlertBanner.Visibility = hasOrphan ? Visibility.Visible : Visibility.Collapsed;
        if (hasOrphan)
        {
            OrphanAlertText.Text = $"Existing unaccepted file detected at {_store.GetCanonicalRelativePath(item)}. It will be preserved under _attempts/preserved_unaccepted/ if you accept a new take.";
        }

        PromptTextBlock.FlowDirection = BidiTextHelper.GetPromptFlowDirection(item.Language);
        PromptTextBlock.FontSize = item.Language is "ar-TN" or "ar-MSA" or "mix-TN-FR-EN" ? 34 : 30;
        PromptTextBlock.Text = BidiTextHelper.FormatPromptForDisplay(item.Text, item.Language);

        if (!string.IsNullOrWhiteSpace(item.PronunciationHint))
        {
            PronunciationHintText.Text = item.PronunciationHint;
            HintCard.Visibility = Visibility.Visible;
        }
        else
        {
            HintCard.Visibility = Visibility.Collapsed;
        }

        int queueIndex = _queue.IndexOf(item) + 1;
        QueueCounterText.Text = _isPreviewMode
            ? $"Preview sample  |  Global {_store.AcceptedCount} / {_store.TotalPrompts} saved"
            : $"Remaining {queueIndex} of {_queue.Count}  |  Global {_store.AcceptedCount + 1} / {_store.TotalPrompts}";

        UpdateMeter(-80.0, ReadVadSettings().SpeechThresholdDbfs);
        DurationText.Text = "00:00.0";
        VadStatusText.Text = "Waiting to start";
        if (!_pendingTake.HasPendingTake)
        {
            _pendingTake.SetIdleOrCompleted(StudioLifecyclePhase.Idle);
        }
        SetState(StudioState.Idle);
    }

    private void ApplyContextControlLocks()
    {
        bool canSwitch = _pendingTake.CanSwitchContext;
        SpeakerComboBox.IsEnabled = canSwitch;
        LangFilterBox.IsEnabled = canSwitch;
        EnvFilterBox.IsEnabled = canSwitch;

        string tip = canSwitch
            ? "Active speaker ID / queue filter (isolated per speaker)"
            : _pendingTake.ContextLockReason;
        SpeakerComboBox.ToolTip = tip;
        LangFilterBox.ToolTip = tip;
        EnvFilterBox.ToolTip = tip;

        bool showBanner = !canSwitch && _pendingTake.PendingTicket is not null;
        PendingLockBanner.Visibility = showBanner ? Visibility.Visible : Visibility.Collapsed;
        if (showBanner && _pendingTake.PendingTicket is StagedAttemptTicket t)
        {
            PendingLockText.Text = $"Context locked to {t.CanonicalSpeakerId}/{t.Prompt.Id} ({t.AttemptId}). Accept, Retry, Skip, or Pause & Exit to unlock speaker/filters.";
        }
    }

    private void SetState(StudioState state)
    {
        _state = state;
        PendingTakeSnapshot? snap = _pendingTake.GetSnapshot();
        switch (state)
        {
            case StudioState.Idle:
                StateDot.Fill = new SolidColorBrush(Color.FromRgb(100, 116, 139));
                StateCard.BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85));
                StateHeadlineText.Text = "Ready — press Start Prompt for 3 s countdown";
                StateHeadlineText.Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 240));
                StateDetailText.Text = "Auto-stop on silence enabled";
                StartBtn.IsEnabled = _currentPrompt is not null && !_isPreviewMode && !_pendingTake.HasPendingTake;
                StopBtn.IsEnabled = false;
                PlayBtn.IsEnabled = false;
                AcceptBtn.IsEnabled = false;
                RetryBtn.IsEnabled = false;
                SkipBtn.IsEnabled = _currentPrompt is not null && !_isPreviewMode;
                break;

            case StudioState.Countdown:
                StateDot.Fill = new SolidColorBrush(Color.FromRgb(245, 158, 11));
                StateCard.BorderBrush = new SolidColorBrush(Color.FromRgb(245, 158, 11));
                StateHeadlineText.Text = $"Starting in {_countdownSecondsLeft}...";
                StateHeadlineText.Foreground = new SolidColorBrush(Color.FromRgb(253, 230, 138));
                StateDetailText.Text = "Microphone warming up (2s memory pre-roll, no disk write)";
                StartBtn.IsEnabled = false;
                StopBtn.IsEnabled = true;
                PlayBtn.IsEnabled = false;
                AcceptBtn.IsEnabled = false;
                RetryBtn.IsEnabled = true;
                SkipBtn.IsEnabled = false;
                break;

            case StudioState.Recording:
                StateDot.Fill = new SolidColorBrush(Color.FromRgb(239, 68, 68));
                StateCard.BorderBrush = new SolidColorBrush(Color.FromRgb(239, 68, 68));
                StateHeadlineText.Text = "RECORDING — speak clearly";
                StateHeadlineText.Foreground = new SolidColorBrush(Color.FromRgb(254, 202, 202));
                StateDetailText.Text = "Stops automatically on silence, or press Space / Stop";
                StartBtn.IsEnabled = false;
                StopBtn.IsEnabled = true;
                PlayBtn.IsEnabled = false;
                AcceptBtn.IsEnabled = false;
                RetryBtn.IsEnabled = true;
                SkipBtn.IsEnabled = false;
                break;

            case StudioState.Review:
                bool valid = snap?.HeaderCheck?.IsValid == true;
                StateDot.Fill = new SolidColorBrush(valid ? Color.FromRgb(16, 185, 129) : Color.FromRgb(239, 68, 68));
                StateCard.BorderBrush = new SolidColorBrush(valid ? Color.FromRgb(16, 185, 129) : Color.FromRgb(239, 68, 68));
                StateHeadlineText.Text = valid ? "Review take — press Enter to Accept (never auto-accepted)" : "Take failed WAV validation — retry";
                StateHeadlineText.Foreground = new SolidColorBrush(valid ? Color.FromRgb(167, 243, 208) : Color.FromRgb(254, 202, 202));
                StartBtn.IsEnabled = false;
                StopBtn.IsEnabled = false;
                PlayBtn.IsEnabled = snap?.Capture is not null && File.Exists(snap.Capture.WavFullPath);
                AcceptBtn.IsEnabled = valid && snap?.Capture is not null && snap.Ticket is not null;
                RetryBtn.IsEnabled = true;
                SkipBtn.IsEnabled = true;
                break;

            case StudioState.Completed:
                StateDot.Fill = new SolidColorBrush(Color.FromRgb(16, 185, 129));
                StateCard.BorderBrush = new SolidColorBrush(Color.FromRgb(16, 185, 129));
                StateHeadlineText.Text = "All queued prompts complete";
                StateDetailText.Text = "";
                StartBtn.IsEnabled = false;
                StopBtn.IsEnabled = false;
                PlayBtn.IsEnabled = false;
                AcceptBtn.IsEnabled = false;
                RetryBtn.IsEnabled = false;
                SkipBtn.IsEnabled = false;
                break;
        }
        ApplyContextControlLocks();
    }

    private void BeginCountdownAndArmMic()
    {
        if (_isPreviewMode || _currentPrompt is null || _state != StudioState.Idle) return;

        if (_store.HasPendingManualReviewTransactions || _store.ManifestReport.HasTrailingCorruption || _store.ManifestReport.HasMidFileCorruption)
        {
            ShowError("Recording blocked: resolve pending recovery/manifest diagnostics in _tx/ or _recovery/ first.");
            return;
        }

        ClearError();
        StopPlaybackIfActive();

        PromptItem prompt = _currentPrompt;
        VadSettings vad = ReadVadSettings();
        int? devIdx = GetSelectedDeviceIndex();
        StagedAttemptTicket ticket = _store.BeginStagedAttempt(prompt);
        if (!_pendingTake.TryBeginCapture(ticket, out string beginErr))
        {
            ShowError(beginErr);
            return;
        }

        _sessionAbortCts = new CancellationTokenSource();
        _manualStopCts = new CancellationTokenSource();
        _startRecordingTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var progress = new Progress<LiveAudioMetrics>(OnLiveAudioMetrics);

        // Arm mic during the 3 s countdown so cold-open latency (~280 ms on Intel SST) and noise floor finish before "0".
        _activeCaptureTask = AudioCaptureEngine.CaptureUtteranceWithVadAsync(
            outputWavPath: ticket.StagingFullPath,
            deviceIndex: devIdx,
            vad: vad,
            startRecordingSignal: _startRecordingTcs.Task,
            manualStopToken: _manualStopCts.Token,
            progress: progress,
            abortToken: _sessionAbortCts.Token);

        _ = ObserveCaptureTaskAsync(ticket, _activeCaptureTask);

        _countdownSecondsLeft = 3;
        SetState(StudioState.Countdown);
        _countdownTimer.Start();
    }

    private void CountdownTimer_Tick(object? sender, EventArgs e)
    {
        _countdownSecondsLeft--;
        if (_countdownSecondsLeft > 0)
        {
            StateHeadlineText.Text = $"Starting in {_countdownSecondsLeft}...";
            return;
        }

        _countdownTimer.Stop();
        if (_state != StudioState.Countdown) return;

        PendingTakeSnapshot? snap = _pendingTake.GetSnapshot();
        if (snap is null || !_pendingTake.TryEnterRecording(snap.Ticket.AttemptId))
        {
            return;
        }

        SetState(StudioState.Recording);
        _startRecordingTcs?.TrySetResult();
    }

    private void OnLiveAudioMetrics(LiveAudioMetrics m)
    {
        if (_isClosing || (_state != StudioState.Countdown && _state != StudioState.Recording)) return;

        UpdateMeter(m.RmsDbfs, m.EffectiveSpeechThresholdDbfs);
        DurationText.Text = TimeSpan.FromMilliseconds(m.ElapsedMs).ToString(@"mm\:ss\.f");

        if (!m.IsActiveRecording)
        {
            VadStatusText.Text = $"Calibrating floor {m.NoiseFloorDbfs:F0} dBFS";
        }
        else if (m.InSilenceCountdown)
        {
            VadStatusText.Text = $"Silence {m.SilenceElapsedMs / 1000.0:F1}s / {m.SilenceTargetMs / 1000.0:F1}s";
        }
        else if (m.SpeechDetected)
        {
            VadStatusText.Text = "Speech detected";
        }
        else
        {
            VadStatusText.Text = "Listening for speech...";
        }
    }

    private async Task ObserveCaptureTaskAsync(StagedAttemptTicket ticket, Task<CaptureResult> task)
    {
        try
        {
            CaptureResult result = await task;
            if (_isClosing || !_pendingTake.IsCurrentAttempt(ticket.AttemptId)) return;

            _countdownTimer.Stop();
            WavHeaderValidationResult headerCheck = AudioCaptureEngine.VerifyWavHeader(result.WavFullPath);
            if (!_pendingTake.TryAttachCaptureResult(ticket, result, headerCheck, out string attachErr))
            {
                ShowError(attachErr);
                return;
            }

            DurationText.Text = TimeSpan.FromMilliseconds(result.DurationMs).ToString(@"mm\:ss\.f");
            VadStatusText.Text = $"Stopped: {result.StopReason}";

            string warnText = result.QualityWarnings.Count > 0
                ? $" · Warnings: {string.Join(", ", result.QualityWarnings)}"
                : " · Quality OK";
            StateDetailText.Text = $"{result.DurationMs:F0} ms · Peak {result.PeakDbfs:F1} dBFS · RMS {result.RmsDbfs:F1} dBFS · Clip {result.ClippedSamples} · SHA {result.WavSha256[..8]}…{warnText}";

            SetState(StudioState.Review);

            if (result.QualityWarnings.Count > 0)
            {
                ShowError($"Quality note: {string.Join(", ", result.QualityWarnings)} (you may Play, Retry, or Accept if it sounds clear).");
            }

            if (SileroVerifyCheck.IsChecked == true)
            {
                _ = AnnotateWithSileroVadAsync(ticket.AttemptId, result.WavFullPath);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when user cancels/retries/pauses during countdown or recording.
        }
        catch (Exception ex)
        {
            _countdownTimer.Stop();
            if (_isClosing) return;

            ShowError($"Recording failed (check microphone connection): {ex.Message}");
            await _store.LogErrorAttemptAsync(ticket, ex.Message);
            if (_pendingTake.IsCurrentAttempt(ticket.AttemptId))
            {
                _pendingTake.MarkResolved(ticket.AttemptId);
            }
            SetState(StudioState.Idle);
        }
        finally
        {
            CleanupCaptureHandles();
        }
    }

    private void CleanupCaptureHandles()
    {
        _manualStopCts?.Dispose();
        _manualStopCts = null;
        _sessionAbortCts?.Dispose();
        _sessionAbortCts = null;
        _startRecordingTcs = null;
        _activeCaptureTask = null;
    }

    private async Task AbortActiveCaptureAsync()
    {
        _countdownTimer.Stop();
        Task<CaptureResult>? active = _activeCaptureTask;
        CancellationTokenSource? abort = _sessionAbortCts;
        if (abort is not null && !abort.IsCancellationRequested)
        {
            abort.Cancel();
        }
        if (active is not null)
        {
            try
            {
                await active;
            }
            catch
            {
                // Ignored on explicit abort.
            }
        }
    }

    private async Task PlayCurrentTakeAsync()
    {
        PendingTakeSnapshot? snap = _pendingTake.GetSnapshot();
        if (snap?.Capture is null || !File.Exists(snap.Capture.WavFullPath) || _isPlayingBack) return;

        string wavPath = snap.Capture.WavFullPath;
        _isPlayingBack = true;
        PlayBtn.Content = "Playing…";
        PlayBtn.IsEnabled = false;
        ClearError();
        try
        {
            _playbackCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await AudioCaptureEngine.PlayWavAsync(wavPath, _playbackCts.Token);
        }
        catch (OperationCanceledException)
        {
            ShowError("Playback stopped or timed out. Your recording is preserved.");
        }
        catch (Exception ex)
        {
            ShowError($"Playback error (recording is preserved): {ex.Message}");
        }
        finally
        {
            _playbackCts?.Dispose();
            _playbackCts = null;
            _isPlayingBack = false;
            PlayBtn.Content = "Play  [P]";
            PlayBtn.IsEnabled = _state == StudioState.Review && _pendingTake.GetSnapshot()?.Capture is not null;
        }
    }

    private void StopPlaybackIfActive()
    {
        if (_playbackCts is not null && !_playbackCts.IsCancellationRequested)
        {
            _playbackCts.Cancel();
        }
    }

    private async Task AcceptCurrentTakeAsync()
    {
        PendingTakeSnapshot? snap = _pendingTake.GetSnapshot();
        if (_state != StudioState.Review || snap?.Capture is null) return;

        StopPlaybackIfActive();
        AcceptBtn.IsEnabled = false;
        try
        {
            await _store.AcceptRecordingAsync(
                snap.Ticket,
                snap.Capture,
                expectedSpeakerId: snap.Ticket.CanonicalSpeakerId,
                expectedPromptId: snap.Ticket.Prompt.Id,
                allowExplicitReplace: false);
            _pendingTake.MarkResolved(snap.Ticket.AttemptId);
            RefreshProgressUi();
            ReloadQueueAndShowFirst();

            if (_currentPrompt is not null && AutoAdvanceCheck.IsChecked == true && !_isPreviewMode)
            {
                BeginCountdownAndArmMic();
            }
        }
        catch (Exception ex)
        {
            ShowError($"Could not save recording: {ex.Message}");
            AcceptBtn.IsEnabled = true;
        }
    }

    private async Task RetryCurrentPromptAsync()
    {
        PendingTakeSnapshot? snap = _pendingTake.GetSnapshot();
        PromptItem? prompt = snap?.Ticket.Prompt ?? _currentPrompt;
        if (prompt is null) return;

        StopPlaybackIfActive();

        if (_state is StudioState.Countdown or StudioState.Recording)
        {
            await AbortActiveCaptureAsync();
            if (snap is not null)
            {
                await _store.ArchiveRejectedAttemptAsync(snap.Ticket, null, "aborted_during_capture_for_retry");
                _pendingTake.MarkResolved(snap.Ticket.AttemptId);
            }
        }
        else if (_state == StudioState.Review && snap is not null)
        {
            await _store.ArchiveRejectedAttemptAsync(snap.Ticket, snap.Capture, "user_retry_rejected");
            _pendingTake.MarkResolved(snap.Ticket.AttemptId);
        }

        RefreshProgressUi();
        ShowPrompt(prompt);
        if (!_isPreviewMode)
        {
            BeginCountdownAndArmMic();
        }
    }

    private async Task SkipCurrentPromptAsync()
    {
        PendingTakeSnapshot? snap = _pendingTake.GetSnapshot();
        PromptItem? prompt = snap?.Ticket.Prompt ?? _currentPrompt;
        if (prompt is null) return;

        StopPlaybackIfActive();

        if (_state is StudioState.Countdown or StudioState.Recording)
        {
            await AbortActiveCaptureAsync();
        }

        if (snap is not null)
        {
            await _store.ArchiveSkippedAttemptAsync(snap.Ticket, snap.Capture);
            _pendingTake.MarkResolved(snap.Ticket.AttemptId);
        }
        else
        {
            await _store.ArchiveSkippedAttemptAsync(prompt, null);
        }

        RefreshProgressUi();

        int idx = _queue.FindIndex(p => p.Id == prompt.Id);
        if (idx >= 0) _queue.RemoveAt(idx);

        if (_queue.Count == 0)
        {
            ReloadQueueAndShowFirst();
        }
        else
        {
            ShowPrompt(_queue[Math.Min(idx, _queue.Count - 1)]);
        }
    }

    private void UpdateMeter(double rmsDbfs, double effectiveThresholdDbfs)
    {
        _lastEffectiveThresholdDbfs = effectiveThresholdDbfs;
        double trackWidth = Math.Max(0.0, MeterTrack.ActualWidth - 2.0);
        if (trackWidth <= 0.0) return;

        const double minDb = -65.0;
        const double maxDb = 0.0;
        double normLevel = Math.Clamp((rmsDbfs - minDb) / (maxDb - minDb), 0.0, 1.0);
        double normThresh = Math.Clamp((effectiveThresholdDbfs - minDb) / (maxDb - minDb), 0.0, 1.0);

        MeterFill.Width = Math.Round(trackWidth * normLevel);
        ThresholdMarker.Margin = new Thickness(Math.Round(trackWidth * normThresh), 0, 0, 0);
        DbReadoutText.Text = rmsDbfs <= -90.0 ? "-- dBFS" : $"{rmsDbfs:F1} dBFS";
    }

    private void ShowError(string message)
    {
        ErrorAlertText.Text = message;
        ErrorAlertBanner.Visibility = Visibility.Visible;
    }

    private void ClearError()
    {
        ErrorAlertText.Text = string.Empty;
        ErrorAlertBanner.Visibility = Visibility.Collapsed;
    }

    private void StartBtn_Click(object sender, RoutedEventArgs e) => BeginCountdownAndArmMic();

    private void StopBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_state == StudioState.Countdown)
        {
            PendingTakeSnapshot? snap = _pendingTake.GetSnapshot();
            _ = AbortActiveCaptureAsync().ContinueWith(async _ =>
            {
                if (snap is not null)
                {
                    try
                    {
                        await _store.ArchiveAbortedOrQuitAttemptAsync(snap.Ticket, null, "user_stopped_during_countdown");
                        _pendingTake.MarkResolved(snap.Ticket.AttemptId);
                    }
                    catch
                    {
                        // Leave pending ticket intact if archival failed so staged WAV is never orphaned silently.
                    }
                }
                Dispatcher.Invoke(() => SetState(StudioState.Idle));
            });
            return;
        }
        if (_state == StudioState.Recording)
        {
            _manualStopCts?.Cancel();
        }
    }

    private async void PlayBtn_Click(object sender, RoutedEventArgs e) => await PlayCurrentTakeAsync();
    private async void AcceptBtn_Click(object sender, RoutedEventArgs e) => await AcceptCurrentTakeAsync();
    private async void RetryBtn_Click(object sender, RoutedEventArgs e) => await RetryCurrentPromptAsync();
    private async void SkipBtn_Click(object sender, RoutedEventArgs e) => await SkipCurrentPromptAsync();

    private async void PauseExitBtn_Click(object sender, RoutedEventArgs e)
    {
        StopPlaybackIfActive();
        if (_state is StudioState.Countdown or StudioState.Recording)
        {
            await AbortActiveCaptureAsync();
        }
        PendingTakeSnapshot? snap = _pendingTake.GetSnapshot();
        if (snap is not null)
        {
            try
            {
                await _store.ArchiveAbortedOrQuitAttemptAsync(
                    snap.Ticket,
                    snap.Capture,
                    "studio_pause_exit_unaccepted");
                _pendingTake.MarkResolved(snap.Ticket.AttemptId);
            }
            catch
            {
                // Preserve exit safety; canonical accepted files and staging WAV remain untouched.
            }
        }
        Close();
    }

    private void VadToggleBtn_Click(object sender, RoutedEventArgs e)
    {
        VadDrawer.Visibility = VadDrawer.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void VadSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_filtersInitialized) return;
        SpeechThreshLabel.Text = $"Speech threshold: {SpeechThreshSlider.Value:F0} dBFS";
        SilenceDurLabel.Text = $"Auto-stop silence: {SilenceDurSlider.Value:F1} s";
        MinDurLabel.Text = $"Min duration: {MinDurSlider.Value:F1} s";
        MaxDurLabel.Text = $"Max duration: {MaxDurSlider.Value:F0} s";
        UpdateMeter(-80.0, SpeechThreshSlider.Value);
    }

    private void MicComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_filtersInitialized) return;
        bool bt = MicComboBox.SelectedItem is ComboBoxItem item && item.Tag is AudioDeviceSummary d && d.IsBluetoothSuspected;
        BtWarningText.Visibility = bt ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FilterBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_filtersInitialized || _suppressContextEvents) return;
        if (!_pendingTake.TryAuthorizeContextSwitch(out string lockReason))
        {
            _suppressContextEvents = true;
            try
            {
                LangFilterBox.SelectedItem = _activeLangFilter;
                EnvFilterBox.SelectedItem = _activeEnvFilter;
            }
            finally
            {
                _suppressContextEvents = false;
            }
            ShowError(lockReason);
            return;
        }
        ReloadQueueAndShowFirst();
    }

    private void SpeakerComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_filtersInitialized || _suppressContextEvents || SpeakerComboBox.SelectedItem is not string selected) return;
        ApplySpeakerSwitch(selected);
    }

    private void SpeakerComboBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!_filtersInitialized || _suppressContextEvents) return;
        ApplySpeakerSwitch(SpeakerComboBox.Text);
    }

    private void ApplySpeakerSwitch(string rawSpeaker)
    {
        if (!_pendingTake.TryAuthorizeContextSwitch(out string lockReason))
        {
            _suppressContextEvents = true;
            try
            {
                SpeakerComboBox.Text = _store.CanonicalSpeakerId;
            }
            finally
            {
                _suppressContextEvents = false;
            }
            ShowError(lockReason);
            return;
        }

        try
        {
            string canonical = RecordingSessionStore.CanonicalizeSpeakerId(rawSpeaker);
            if (string.Equals(canonical, _store.CanonicalSpeakerId, StringComparison.Ordinal))
            {
                return;
            }
            _store.SetActiveSpeaker(canonical);
            if (!SpeakerComboBox.Items.Cast<object>().Any(i => string.Equals(i.ToString(), canonical, StringComparison.Ordinal)))
            {
                SpeakerComboBox.Items.Add(canonical);
            }
            _suppressContextEvents = true;
            try
            {
                SpeakerComboBox.Text = canonical;
            }
            finally
            {
                _suppressContextEvents = false;
            }
            StoragePathText.Text = $"Local: {_store.OutputRoot}  |  Speaker: {_store.CanonicalSpeakerId}";
            RefreshProgressUi();
            ReloadQueueAndShowFirst();
        }
        catch (Exception ex)
        {
            ShowError($"Invalid speaker ID: {ex.Message}");
            _suppressContextEvents = true;
            try
            {
                SpeakerComboBox.Text = _store.CanonicalSpeakerId;
            }
            finally
            {
                _suppressContextEvents = false;
            }
        }
    }

    private void MeterTrack_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateMeter(_isPreviewMode ? -28.0 : -80.0, _lastEffectiveThresholdDbfs);
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_isPreviewMode) return;
        // Let ComboBox/Slider handle arrow/tab keys normally
        if (e.Key == Key.Q)
        {
            e.Handled = true;
            PauseExitBtn_Click(this, new RoutedEventArgs());
        }
        else if (e.Key == Key.Enter && _state == StudioState.Review && AcceptBtn.IsEnabled)
        {
            e.Handled = true;
            await AcceptCurrentTakeAsync();
        }
        else if (e.Key == Key.Enter && _state == StudioState.Idle && StartBtn.IsEnabled)
        {
            e.Handled = true;
            BeginCountdownAndArmMic();
        }
        else if (e.Key == Key.Space && _state == StudioState.Recording)
        {
            e.Handled = true;
            _manualStopCts?.Cancel();
        }
        else if (e.Key == Key.P && _state == StudioState.Review && PlayBtn.IsEnabled)
        {
            e.Handled = true;
            await PlayCurrentTakeAsync();
        }
        else if (e.Key == Key.R && _state is StudioState.Review or StudioState.Recording or StudioState.Countdown)
        {
            e.Handled = true;
            await RetryCurrentPromptAsync();
        }
        else if (e.Key == Key.S && _state is StudioState.Idle or StudioState.Review)
        {
            e.Handled = true;
            await SkipCurrentPromptAsync();
        }
    }

    private async Task AnnotateWithSileroVadAsync(string attemptId, string wavPath)
    {
        try
        {
            VadStatusText.Text = "Silero VAD analyzing…";
            _sileroVad ??= new SileroVadEngine();
            VadEvaluationResult eval = await Task.Run(() => _sileroVad.DetectSpeechInWavAsync(wavPath));
            if (_isClosing || !_pendingTake.IsCurrentAttempt(attemptId) || _state != StudioState.Review) return;

            string span = eval.SpeechDetected && eval.FirstSpeechStartMs.HasValue && eval.LastSpeechEndMs.HasValue
                ? $"speech {eval.FirstSpeechStartMs:F0}–{eval.LastSpeechEndMs:F0} ms ({eval.SegmentCount} seg)"
                : "NO speech detected by Silero";
            VadStatusText.Text = $"Silero: {span} · {eval.ProcessingTimeMs:F0} ms";
        }
        catch (Exception ex)
        {
            if (_isClosing || !_pendingTake.IsCurrentAttempt(attemptId)) return;
            VadStatusText.Text = $"Silero fallback (energy only): {ex.GetType().Name}";
        }
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _isClosing = true;
        _countdownTimer.Stop();
        StopPlaybackIfActive();
        _sessionAbortCts?.Cancel();
        if (_sileroVad is not null)
        {
            _ = _sileroVad.DisposeAsync();
            _sileroVad = null;
        }
    }

    /// <summary>
    /// Display-only screenshot generator: renders one preview PNG for each of the 5 target languages
    /// using actual prompts from corpus_200.jsonl. Zero microphone activation, zero playback, zero writes to OrbitPhase0Audio.
    /// </summary>
    public void RenderLanguagePreviewsAndExit(string outDir)
    {
        string[] targetIds = ["U001", "U051", "U101", "U141", "U181"];
        string[] states = ["ready", "recording", "review", "noisy", "countdown"];
        double width = 1240;
        double height = 790;

        // Render detached from the window's live layout chrome with explicit 96 DPI scale matching the machine DPI.
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        var root = (FrameworkElement)Content;
        Content = null;
        root.Width = double.NaN;
        root.Height = double.NaN;
        var host = new Border
        {
            Width = width,
            Height = height,
            Background = Background,
            Child = root
        };

        for (int i = 0; i < targetIds.Length; i++)
        {
            PromptItem? item = _store.Prompts.FirstOrDefault(p => p.Id == targetIds[i]);
            if (item is null) continue;

            ShowPrompt(item);
            ApplyPreviewVisualState(states[i]);

            host.Measure(new Size(width, height));
            host.Arrange(new Rect(0, 0, width, height));
            host.UpdateLayout();

            int pxW = (int)Math.Ceiling(width * dpi.DpiScaleX);
            int pxH = (int)Math.Ceiling(height * dpi.DpiScaleY);
            var rtb = new RenderTargetBitmap(pxW, pxH, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            rtb.Render(host);

            string fileName = $"preview_{item.Language}.png";
            string outPath = Path.Combine(outDir, fileName);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using FileStream fs = File.Create(outPath);
            encoder.Save(fs);
        }
    }

    private void ApplyPreviewVisualState(string mode)
    {
        switch (mode)
        {
            case "recording":
                StateDot.Fill = new SolidColorBrush(Color.FromRgb(239, 68, 68));
                StateCard.BorderBrush = new SolidColorBrush(Color.FromRgb(239, 68, 68));
                StateHeadlineText.Text = "RECORDING (Preview) — speak clearly";
                StateHeadlineText.Foreground = new SolidColorBrush(Color.FromRgb(254, 202, 202));
                StateDetailText.Text = "Auto-stop after 1.5 s silence";
                DurationText.Text = "00:03.8";
                VadStatusText.Text = "Speech detected";
                UpdateMeter(-21.5, -38.0);
                StopBtn.IsEnabled = true;
                StartBtn.IsEnabled = false;
                break;

            case "review":
                StateDot.Fill = new SolidColorBrush(Color.FromRgb(16, 185, 129));
                StateCard.BorderBrush = new SolidColorBrush(Color.FromRgb(16, 185, 129));
                StateHeadlineText.Text = "Review take (Preview) — press Enter to Accept";
                StateHeadlineText.Foreground = new SolidColorBrush(Color.FromRgb(167, 243, 208));
                StateDetailText.Text = "4,120 ms · Peak -5.8 dBFS · RMS -26.4 dBFS · Clip 0 · WAV OK";
                DurationText.Text = "00:04.1";
                VadStatusText.Text = "Stopped: AutoSilence";
                UpdateMeter(-48.0, -38.0);
                PlayBtn.IsEnabled = true;
                AcceptBtn.IsEnabled = true;
                RetryBtn.IsEnabled = true;
                StartBtn.IsEnabled = false;
                break;

            case "noisy":
                NoisyAlertBanner.Visibility = Visibility.Visible;
                PromptEnvBadge.Background = new SolidColorBrush(Color.FromRgb(120, 53, 15));
                PromptEnvText.Text = "NOISY (SAMPLE)";
                PromptEnvText.Foreground = new SolidColorBrush(Color.FromRgb(253, 230, 138));
                VadDrawer.Visibility = Visibility.Visible;
                UpdateMeter(-40.0, -32.0);
                VadStatusText.Text = "Adaptive floor active";
                break;

            case "countdown":
                StateDot.Fill = new SolidColorBrush(Color.FromRgb(245, 158, 11));
                StateCard.BorderBrush = new SolidColorBrush(Color.FromRgb(245, 158, 11));
                StateHeadlineText.Text = "Starting in 2... (Preview)";
                StateHeadlineText.Foreground = new SolidColorBrush(Color.FromRgb(253, 230, 138));
                StateDetailText.Text = "Microphone warming up (2s memory pre-roll)";
                VadDrawer.Visibility = Visibility.Collapsed;
                UpdateMeter(-52.0, -38.0);
                VadStatusText.Text = "Calibrating floor -52 dBFS";
                break;

            default:
                UpdateMeter(-58.0, -38.0);
                VadStatusText.Text = "Waiting to start (Preview)";
                break;
        }
    }
}
