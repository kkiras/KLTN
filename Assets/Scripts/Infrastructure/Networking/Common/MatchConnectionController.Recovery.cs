using System;
using System.Collections;
using System.Threading.Tasks;
using KLTN.Game.Domain;
using KLTN.Game.Networking;
using KLTN.Infrastructure.CloudCode;
using Unity.Services.Authentication;
using Unity.Services.Core;
using UnityEngine;
using UnityEngine.SceneManagement;

public sealed partial class MatchConnectionController
{
    [Serializable]
    private sealed class SavedMatch
    {
        public string owner;
        public string matchId;
        public Route route;
        public string ip;
        public int port;
        public string code;
        public string sessionId;
        public bool awaitingResult;
    }

    private SavedMatch saved;
    private int recoveryView;
    private string expectedResumeId;
    private const string RecoveryKey = "MatchRecovery.v1.";
    private const string FailureDrawStatus = "server_failure_draw";
    private const string FailureDrawMessage = "Không thể kết nối tới máy chủ. Trận đã kết thúc với kết quả Hòa.";
    private string dismissedMatchId;
    private string dismissedOwner;

    private IEnumerator WaitForDedicatedServer()
    {
        int view = ++recoveryView;
        string matchId = dedicatedMatchId;
        expectedResumeId = matchId;
        string player = SignedInPlayer;
        var previousSnapshot = MatchProjectionRegistry.Current.Current;
        reconnecting = true;
        float deadline = Time.realtimeSinceStartup + AttemptTimeoutSeconds;
        float nextAttempt = 0f;
        float nextCheck = 0f;
        Task<RecoveryReply> check = null;
        RecoveryReply terminal = null;
        overlay.ShowDialog("Đang chờ phản hồi từ máy chủ");
        // NGO completes transport shutdown after the stopped callback returns.
        yield return null;
        while (view == recoveryView && player == SignedInPlayer)
        {
            if (check != null && check.IsCompleted)
            {
                var reply = check.Result;
                check = null;
                if (IsTerminal(reply?.Status)) { terminal = reply; break; }
                nextCheck = Time.realtimeSinceStartup + 2f;
            }
            var network = hookedManager;
            var snapshot = MatchProjectionRegistry.Current.Current;
            if (attemptActive && network != null && network.IsConnectedClient && snapshot != null &&
                snapshot != previousSnapshot && snapshot.matchId == matchId && snapshot.matchStartedUtcMs > 0)
            {
                attemptActive = reconnecting = false;
                overlay.HideDialog();
                yield break;
            }
            if (Time.realtimeSinceStartup >= deadline) break;
            if (saved?.matchId == matchId && check == null && Time.realtimeSinceStartup >= nextCheck)
                check = CheckDedicatedStatusAsync(matchId);
            if (network != null && !network.IsListening && !network.ShutdownInProgress &&
                Time.realtimeSinceStartup >= nextAttempt)
            {
                attemptActive = true;
                StartDedicatedClient(network);
                nextAttempt = Time.realtimeSinceStartup + RetryDelaySeconds;
            }
            yield return null;
        }
        if (view != recoveryView) yield break;
        matchRunning = false;
        if (hookedManager != null && hookedManager.IsListening) hookedManager.Shutdown();
        attemptActive = reconnecting = false;
        if (player != SignedInPlayer) { overlay.HideDialog(); yield break; }
        if (terminal != null) ShowRecoveryResult(terminal);
        else
        {
            overlay.ShowDialog("Chưa thể xác nhận kết quả trận đấu.",
                "Kiểm tra lại", () => StartCoroutine(WaitForDedicatedServer()), BackToMenuText, DismissRecovery);
            if (saved?.matchId == matchId) _ = WatchDismissibleResultAsync(view, check);
        }
    }

    private static async Task<RecoveryReply> CheckDedicatedStatusAsync(string matchId)
    {
        try { return await ListenMatchClient.GetRecoveryStatusAsync(matchId, false); }
        catch (Exception ex) { Debug.LogWarning($"[Reconnect] {ex.Message}"); return null; }
    }

    private static bool IsTerminal(string status) =>
        status == FailureDrawStatus || status == "won" || status == "lost" || status == "finished";

    private void ShowRecoveryResult(RecoveryReply reply)
    {
        string status = reply.Status;
        if (status == FailureDrawStatus)
        {
            string id = saved?.matchId ?? dedicatedMatchId;
            string owner = SignedInPlayer;
            overlay.ShowDialog(FailureDrawMessage, "Xác nhận", () =>
            {
                if (owner != SignedInPlayer) { overlay.HideDialog(); return; }
                if (saved?.matchId == id) ClearSaved();
                if (!string.IsNullOrEmpty(owner))
                {
                    PlayerPrefs.SetString(RecoveryKey + owner + ".ack", id);
                    PlayerPrefs.Save();
                    _ = AcknowledgeDrawAsync(id);
                }
                overlay.HideDialog();
                if (SceneManager.GetActiveScene().name == SceneNames.GameScene)
                {
                    var presenter = FindAnyObjectByType<MatchResultPresenter>();
                    if (presenter != null) presenter.ShowServerFailureDraw(id, reply.Settlement);
                    else ShowFinal(FailureDrawMessage);
                }
            });
            return;
        }
        if (saved != null) ClearSaved();
        ShowFinal(status == "won" ? "Trận đã kết thúc. Bạn thắng."
            : status == "lost" ? "Trận đã kết thúc. Bạn thua." : "Trận đã kết thúc.");
    }

    private static async Task AcknowledgeDrawAsync(string id)
    {
        try { await ListenMatchClient.RecoverAsync(id, false, acknowledge: true); }
        catch (Exception ex) { Debug.LogWarning($"[Reconnect] {ex.Message}"); }
    }

    private void DismissRecovery()
    {
        recoveryView++;
        dismissedMatchId = saved?.matchId;
        dismissedOwner = SignedInPlayer;
        overlay.HideDialog();
        if (SceneManager.GetActiveScene().name != SceneNames.MainMenu) GoToMainMenu();
        else if (saved != null) _ = WatchDismissibleResultAsync(recoveryView, null);
    }

    private async Task WatchDismissibleResultAsync(int view, Task<RecoveryReply> inFlight)
    {
        var scene = SceneManager.GetActiveScene();
        while (ViewingRecovery(view) && SceneManager.GetActiveScene() == scene)
        {
            var status = await (inFlight ?? CheckDedicatedStatusAsync(saved.matchId));
            inFlight = null;
            if (!ViewingRecovery(view) || SceneManager.GetActiveScene() != scene) return;
            if (IsTerminal(status?.Status)) { ShowRecoveryResult(status); return; }
            await FrameDelay.Delay(10000);
        }
    }

    private static string SignedInPlayer => UnityServices.State == ServicesInitializationState.Initialized
        && AuthenticationService.Instance.IsSignedIn ? AuthenticationService.Instance.PlayerId : null;

    private void TrackRecovery(MatchSnapshotDto snapshot)
    {
        string owner = SignedInPlayer;
        if (route == Route.None || string.IsNullOrEmpty(owner) || string.IsNullOrEmpty(snapshot.matchId))
            return;
        if (expectedResumeId != null && snapshot.matchId != expectedResumeId)
        {
            if (!IsLeaving) GoToMainMenu();
            return;
        }
        expectedResumeId = null;
        if (snapshot.outcome != (int)MatchOutcome.Running)
        {
            if (saved?.matchId == snapshot.matchId && saved.owner == owner && !saved.awaitingResult)
            {
                saved.awaitingResult = true;
                SaveRecord();
                OnSettlementConfirmed(MatchSettlementRegistry.Current);
            }
            return;
        }
        if (saved?.matchId == snapshot.matchId && saved.owner == owner) return;
        saved = new SavedMatch {
            owner = owner, matchId = snapshot.matchId, route = route, ip = dedicatedIp,
            port = dedicatedPort, code = listenJoinCode, sessionId = UgsSessionService.Instance.SessionId
        };
        SaveRecord();
        _ = SaveCloudRouteAsync(saved);
    }

    private async Task SaveCloudRouteAsync(SavedMatch record)
    {
        string json = JsonUtility.ToJson(record);
        while (this != null && saved == record && SignedInPlayer == record.owner)
        {
            try
            {
                await ListenMatchClient.SaveRecoveryAsync(record.matchId, json);
                return;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Reconnect] Could not save recovery route: {ex.Message}");
            }
            await FrameDelay.Delay(3000);
        }
    }

    private void OnSettlementConfirmed(MatchSettlementDto receipt)
    {
        if (receipt == null || saved == null || receipt.matchId != saved.matchId
            || saved.owner != SignedInPlayer || string.IsNullOrEmpty(receipt.result)) return;
        var state = (MatchSettlementState)receipt.state;
        if (state == MatchSettlementState.Saved || state == MatchSettlementState.PrivateMatch) ClearSaved();
    }

    private void SaveRecord()
    {
        PlayerPrefs.SetString(RecoveryKey + saved.owner, JsonUtility.ToJson(saved));
        PlayerPrefs.Save();
    }

    private void ClearSaved()
    {
        PlayerPrefs.DeleteKey(RecoveryKey + saved.owner);
        PlayerPrefs.Save();
        saved = null;
        if (!reconnecting) recoveryView++;
    }

    /// <summary>Restore only the authenticated player's previous match on this device.</summary>
    public static void RestoreAtMenu()
    {
        string player = SignedInPlayer;
        if (string.IsNullOrEmpty(player)) return;
        _ = RestoreAtMenuAsync(player);
    }

    private static async Task RestoreAtMenuAsync(string player)
    {
        string json;
        try
        {
            json = await ListenMatchClient.FindRecoveryAsync();
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[Reconnect] MainMenu lookup failed: {ex.Message}");
            if (player == SignedInPlayer &&
                UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == SceneNames.MainMenu)
                Ensure().overlay.ShowDialog("Chưa kiểm tra được trận đang chơi. Vui lòng thử lại.",
                    "Kiểm tra lại", RestoreAtMenu, "Đóng", () => Ensure().overlay.HideDialog());
            return;
        }
        if (player != SignedInPlayer ||
            UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != SceneNames.MainMenu) return;
        if (string.IsNullOrEmpty(json)) json = PlayerPrefs.GetString(RecoveryKey + player);
        if (string.IsNullOrEmpty(json)) return;
        var record = JsonUtility.FromJson<SavedMatch>(json);
        if (record == null || record.owner != player || string.IsNullOrEmpty(record.matchId)) return;
        if (PlayerPrefs.GetString(RecoveryKey + player + ".ack") == record.matchId)
        {
            _ = AcknowledgeDrawAsync(record.matchId);
            return;
        }
        var controller = Ensure();
        controller.saved = record;
        controller.route = record.route;
        controller.dedicatedIp = record.ip;
        controller.dedicatedPort = (ushort)record.port;
        controller.dedicatedMatchId = record.matchId;
        controller.listenJoinCode = record.code;
        if (record.matchId == controller.dismissedMatchId && record.owner == controller.dismissedOwner)
            _ = controller.WatchDismissibleResultAsync(++controller.recoveryView, null);
        else controller.OpenRecovery();
    }

    public static void ShowRegistrationFailure()
    {
        Ensure().ShowFinal("Chưa thể xác nhận đủ hai người chơi. Trận chưa bắt đầu.");
    }

    private void OpenRecovery()
    {
        overlay.HideBanner();
        ShowWaiting("Đang kiểm tra trạng thái trận…");
        _ = WatchRecoveryAsync(++recoveryView, false);
    }

    private bool ViewingRecovery(int view)
    {
        return this != null && recoveryView == view && saved != null && saved.owner == SignedInPlayer;
    }

    private void SurrenderFromMenu()
    {
        ShowWaiting("Đang gửi yêu cầu đầu hàng…");
        _ = WatchRecoveryAsync(++recoveryView, true);
    }

    private async Task WatchRecoveryAsync(int view, bool surrender)
    {
        float deadline = Time.realtimeSinceStartup + AttemptTimeoutSeconds;
        while (ViewingRecovery(view))
        {
            try
            {
                var call = ListenMatchClient.GetRecoveryStatusAsync(saved.matchId, surrender);
                int remaining = Mathf.Max(1, Mathf.CeilToInt((deadline - Time.realtimeSinceStartup) * 1000));
                if (await Task.WhenAny(call, FrameDelay.Delay(remaining)) != call)
                {
                    _ = call.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                    throw new TimeoutException();
                }
                var reply = await call;
                string status = reply.Status;
                if (!ViewingRecovery(view)) return;
                surrender = false;
                if (IsTerminal(status))
                {
                    ShowRecoveryResult(reply);
                    return;
                }
                if (Time.realtimeSinceStartup >= deadline) throw new TimeoutException();
                if (status == "pending") ShowWaiting("Đã gửi yêu cầu đầu hàng. Đang chờ kết quả…");
                else if (status == "verifying") ShowWaiting("Đang chờ phản hồi từ máy chủ");
                else if (status == "preparing") ShowWaiting("Đang xác nhận trận đấu…");
                else if (status != "active") throw new InvalidOperationException("Unknown match status.");
                else if (saved.awaitingResult)
                    ShowWaiting("Trận đã kết thúc. Đang chờ xác nhận kết quả…");
                else if (route == Route.ListenHost)
                    ShowWaiting("Phòng đã đóng. Đang chờ xác nhận kết quả…");
                else
                {
                    overlay.ShowDialog("Bạn có trận đang diễn ra. Chọn Thoát trận sẽ được tính là đầu hàng.",
                        RejoinText, ResumeSavedMatch, "Thoát trận", SurrenderFromMenu, DismissRecovery);
                    deadline = Time.realtimeSinceStartup + AttemptTimeoutSeconds;
                }
            }
            catch (Exception exception)
            {
                if (!ViewingRecovery(view)) return;
                Debug.LogWarning($"[Reconnect] Cannot confirm match status: {exception.Message}");
                overlay.ShowDialog("Chưa xác nhận được kết quả. Kiểm tra kết nối rồi thử lại.",
                    "Kiểm tra lại", OpenRecovery, BackToMenuText, DismissRecovery);
                return;
            }
            await FrameDelay.Delay(3000);
        }
    }

    private void ShowWaiting(string message) =>
        overlay.ShowDialog(message, BackToMenuText, DismissRecovery);

    private bool allowQuit;
    private bool sendingQuit;

    private bool OnQuitRequested()
    {
        if (allowQuit || route != Route.ListenHost || saved == null || !matchRunning) return true;
        if (!sendingQuit) _ = ReportHostQuitAsync(saved.matchId);
        return false;
    }

    private async Task ReportHostQuitAsync(string matchId)
    {
        sendingQuit = true;
        try
        {
            // A forced shutdown or unavailable backend falls back to the host lease.
            var report = ListenMatchClient.RecoverAsync(matchId, true);
            if (await Task.WhenAny(report, FrameDelay.Delay(2000)) == report) await report;
            else _ = report.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        }
        catch (Exception ex) { Debug.LogWarning($"[Reconnect] Closing host: {ex.Message}"); }
        allowQuit = true;
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }

    private void ResumeSavedMatch()
    {
        if (saved == null || saved.owner != SignedInPlayer || reconnecting) return;
        recoveryView++;
        expectedResumeId = saved.matchId;
        if (route == Route.Dedicated) StartCoroutine(ReconnectDedicated());
        else if (route == Route.ListenGuest) RejoinListenSession();
    }
}
