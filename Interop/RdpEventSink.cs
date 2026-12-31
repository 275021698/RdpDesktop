using MSTSCLib;
using System.Runtime.InteropServices;

namespace RdpDesktop.Interop;

/// <summary>
/// IMsTscAxEvents（dispinterface，Guid 取自 mstscax 类型库）的可实现副本。
/// 必须实现全部 34 个事件（含空实现），否则控件 Invoke 未实现的 DispId 会报错。
/// </summary>
[ComVisible(true)]
[Guid("336d5562-efa8-482e-8cb3-c5c0fc7a7db6")]
[InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
public interface IMsTscAxEventsSink
{
    [DispId(1)] void OnConnecting();
    [DispId(2)] void OnConnected();
    [DispId(3)] void OnLoginComplete();
    [DispId(4)] void OnDisconnected([MarshalAs(UnmanagedType.I4)] int discReason);
    [DispId(5)] void OnEnterFullScreenMode();
    [DispId(6)] void OnLeaveFullScreenMode();
    [DispId(7)]
    void OnChannelReceivedData(
        [MarshalAs(UnmanagedType.BStr)] string chanName,
        [MarshalAs(UnmanagedType.BStr)] string data);
    [DispId(8)] void OnRequestGoFullScreen();
    [DispId(9)] void OnRequestLeaveFullScreen();
    [DispId(10)] void OnFatalError([MarshalAs(UnmanagedType.I4)] int errorCode);
    [DispId(11)] void OnWarning([MarshalAs(UnmanagedType.I4)] int warningCode);
    [DispId(12)]
    void OnRemoteDesktopSizeChange(
        [MarshalAs(UnmanagedType.I4)] int width,
        [MarshalAs(UnmanagedType.I4)] int height);
    [DispId(13)] void OnIdleTimeoutNotification();
    [DispId(14)] void OnRequestContainerMinimize();
    [DispId(15)] void OnConfirmClose([MarshalAs(UnmanagedType.VariantBool)] ref bool pfAllowClose);
    [DispId(16)]
    void OnReceivedTSPublicKey(
        [MarshalAs(UnmanagedType.BStr)] string publicKey,
        [MarshalAs(UnmanagedType.VariantBool)] ref bool pfContinueLogon);
    [DispId(17)]
    void OnAutoReconnecting(
        [MarshalAs(UnmanagedType.I4)] int disconnectReason,
        [MarshalAs(UnmanagedType.I4)] int attemptCount,
        ref AutoReconnectContinueState pArcContinueStatus);
    [DispId(18)] void OnAuthenticationWarningDisplayed();
    [DispId(19)] void OnAuthenticationWarningDismissed();
    [DispId(20)]
    void OnRemoteProgramResult(
        [MarshalAs(UnmanagedType.BStr)] string bstrRemoteProgram,
        RemoteProgramResult lError,
        [MarshalAs(UnmanagedType.VariantBool)] bool vbIsExecutable);
    [DispId(21)]
    void OnRemoteProgramDisplayed(
        [MarshalAs(UnmanagedType.VariantBool)] bool vbDisplayed,
        [MarshalAs(UnmanagedType.U4)] uint uDisplayInformation);
    [DispId(22)] void OnLogonError([MarshalAs(UnmanagedType.I4)] int lError);
    [DispId(23)] void OnFocusReleased([MarshalAs(UnmanagedType.I4)] int iDirection);
    [DispId(24)] void OnUserNameAcquired([MarshalAs(UnmanagedType.BStr)] string bstrUserName);
    [DispId(26)] void OnMouseInputModeChanged([MarshalAs(UnmanagedType.VariantBool)] bool fMouseModeRelative);
    [DispId(28)] void OnServiceMessageReceived([MarshalAs(UnmanagedType.BStr)] string serviceMessage);
    [DispId(29)]
    void OnRemoteWindowDisplayed(
        [MarshalAs(UnmanagedType.VariantBool)] bool vbDisplayed,
        ref _RemotableHandle hwnd,
        RemoteWindowDisplayedAttribute windowAttribute);
    [DispId(30)] void OnConnectionBarPullDown();
    [DispId(32)]
    void OnNetworkStatusChanged(
        [MarshalAs(UnmanagedType.U4)] uint qualityLevel,
        [MarshalAs(UnmanagedType.I4)] int bandwidth,
        [MarshalAs(UnmanagedType.I4)] int rtt);
    [DispId(33)] void OnAutoReconnected();
    [DispId(34)]
    void OnAutoReconnecting2(
        [MarshalAs(UnmanagedType.I4)] int disconnectReason,
        [MarshalAs(UnmanagedType.VariantBool)] bool networkAvailable,
        [MarshalAs(UnmanagedType.I4)] int attemptCount,
        [MarshalAs(UnmanagedType.I4)] int maxAttemptCount);
    [DispId(35)] void OnDevicesButtonPressed();
}

/// <summary>事件 sink 实现：把 RDP ActiveX 的 COM 事件转发为 C# 事件。</summary>
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
[Guid("7E4C0A21-3F8B-4A55-9D2A-61B0A5C0FF11")]
public sealed class RdpEventSink : IMsTscAxEventsSink
{
    public event Action? Connecting;
    public event Action? Connected;
    public event Action? LoginComplete;
    public event Action<int>? Disconnected;
    public event Action<int>? FatalError;
    public event Action<int>? LogonError;
    public event Action? AutoReconnected;
    public event Action<int, int, int>? AutoReconnecting2;
    public event Action<int, int>? RemoteDesktopSizeChanged;

    void IMsTscAxEventsSink.OnConnecting() => Connecting?.Invoke();
    void IMsTscAxEventsSink.OnConnected() => Connected?.Invoke();
    void IMsTscAxEventsSink.OnLoginComplete() => LoginComplete?.Invoke();
    void IMsTscAxEventsSink.OnDisconnected(int discReason) => Disconnected?.Invoke(discReason);
    void IMsTscAxEventsSink.OnFatalError(int errorCode) => FatalError?.Invoke(errorCode);
    void IMsTscAxEventsSink.OnLogonError(int lError) => LogonError?.Invoke(lError);
    void IMsTscAxEventsSink.OnAutoReconnected() => AutoReconnected?.Invoke();
    void IMsTscAxEventsSink.OnAutoReconnecting2(int disconnectReason, bool networkAvailable,
        int attemptCount, int maxAttemptCount) =>
        AutoReconnecting2?.Invoke(disconnectReason, attemptCount, maxAttemptCount);
    void IMsTscAxEventsSink.OnRemoteDesktopSizeChange(int width, int height) =>
        RemoteDesktopSizeChanged?.Invoke(width, height);

    // ---- 与会话无关的事件：空实现（必须存在，避免 DISP_E_MEMBERNOTFOUND）----
    void IMsTscAxEventsSink.OnEnterFullScreenMode() { }
    void IMsTscAxEventsSink.OnLeaveFullScreenMode() { }
    void IMsTscAxEventsSink.OnChannelReceivedData(string chanName, string data) { }
    void IMsTscAxEventsSink.OnRequestGoFullScreen() { }
    void IMsTscAxEventsSink.OnRequestLeaveFullScreen() { }
    void IMsTscAxEventsSink.OnWarning(int warningCode) { }
    void IMsTscAxEventsSink.OnIdleTimeoutNotification() { }
    void IMsTscAxEventsSink.OnRequestContainerMinimize() { }
    void IMsTscAxEventsSink.OnConfirmClose(ref bool pfAllowClose) { }
    void IMsTscAxEventsSink.OnReceivedTSPublicKey(string publicKey, ref bool pfContinueLogon) { }
    void IMsTscAxEventsSink.OnAutoReconnecting(int disconnectReason, int attemptCount,
        ref AutoReconnectContinueState pArcContinueStatus)
    { }
    void IMsTscAxEventsSink.OnAuthenticationWarningDisplayed() { }
    void IMsTscAxEventsSink.OnAuthenticationWarningDismissed() { }
    void IMsTscAxEventsSink.OnRemoteProgramResult(string bstrRemoteProgram,
        RemoteProgramResult lError, bool vbIsExecutable)
    { }
    void IMsTscAxEventsSink.OnRemoteProgramDisplayed(bool vbDisplayed, uint uDisplayInformation) { }
    void IMsTscAxEventsSink.OnFocusReleased(int iDirection) { }
    void IMsTscAxEventsSink.OnUserNameAcquired(string bstrUserName) { }
    void IMsTscAxEventsSink.OnMouseInputModeChanged(bool fMouseModeRelative) { }
    void IMsTscAxEventsSink.OnServiceMessageReceived(string serviceMessage) { }
    void IMsTscAxEventsSink.OnRemoteWindowDisplayed(bool vbDisplayed, ref _RemotableHandle hwnd,
        RemoteWindowDisplayedAttribute windowAttribute)
    { }
    void IMsTscAxEventsSink.OnConnectionBarPullDown() { }
    void IMsTscAxEventsSink.OnNetworkStatusChanged(uint qualityLevel, int bandwidth, int rtt) { }
    void IMsTscAxEventsSink.OnDevicesButtonPressed() { }
}

