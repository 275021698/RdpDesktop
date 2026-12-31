using System.Runtime.InteropServices;

namespace RdpDesktop.Interop;

// ============================================================
// 调用侧（[ComImport]，用于对 OCX 的 QI/调用）
// ============================================================

/// <summary>IOleObject 调用侧（仅声明所用方法及对齐所需的前置方法）。</summary>
[ComImport]
[Guid("00000112-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOleObjectCaller
{
    [PreserveSig] int SetClientSite(IntPtr pClientSite);
    [PreserveSig] int GetClientSite(out IntPtr ppClientSite);
    [PreserveSig]
    int SetHostNames([MarshalAs(UnmanagedType.LPWStr)] string pszContainerApp,
        [MarshalAs(UnmanagedType.LPWStr)] string pszContainerObj);
    [PreserveSig] int Close(uint dwSaveOption);
    [PreserveSig] int SetMoniker(uint dwWhichMoniker, IntPtr pMoniker);
    [PreserveSig] int GetMoniker(uint dwAssign, uint dwWhichMoniker, out IntPtr ppmk);
    [PreserveSig] int InitFromData(IntPtr pDataObject, [MarshalAs(UnmanagedType.Bool)] bool fCreation, int dwReserved);
    [PreserveSig] int GetClipboardData(uint dwReserved, out IntPtr ppDataOut);
    [PreserveSig]
    int DoVerb(uint iVerb, IntPtr pMsg, IntPtr pActiveSite, int lindex,
        IntPtr hwndContainer, ref NativeMethods.RECT pPosRect);                 // vtable slot 11
    [PreserveSig] int EnumVerbs(out IntPtr ppEnumOleVerb);                      // 12
    [PreserveSig] int Update();                                                 // 13
    [PreserveSig] int IsUpToDate();                                             // 14
    [PreserveSig] int GetUserClassID(out Guid pClsid);                          // 15
    [PreserveSig] int GetUserType(uint dwFormOfType, out IntPtr pszUserType);   // 16
    [PreserveSig] int SetExtent(uint dwAspect, ref NativeMethods.SIZEL psizel);   // slot 17
    [PreserveSig] int GetExtent(uint dwAspect, out NativeMethods.SIZEL psizel);   // slot 18
    [PreserveSig] int Advise(IntPtr pAdviseSink, out uint pdwConnection);         // 19
    [PreserveSig] int Unadvise(uint dwConnection);                                // 20
    [PreserveSig] int EnumAdvise(out IntPtr ppEnumAdvise);                        // 21
    [PreserveSig] int GetMiscStatus(uint dwAspect, out uint pdwStatus);           // 22（AxHost RealizeStyles 调用点）
    [PreserveSig] int SetColorScheme(IntPtr pLogpal);                             // 23
}

/// <summary>IPersistStreamInit 调用侧（CoCreate 出来的 OCX 需要 InitNew 初始化）。</summary>
[ComImport]
[Guid("7FD52380-4E07-101B-AE2D-08002B2EC713")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPersistStreamInitCaller
{
    [PreserveSig] int GetClassID(out Guid pClassID);
    [PreserveSig] int IsDirty();
    [PreserveSig] int Load(IntPtr pStm);
    [PreserveSig] int Save(IntPtr pStm, [MarshalAs(UnmanagedType.Bool)] bool fClearDirty);
    [PreserveSig] int GetSizeMax(out long pcbSize);
    [PreserveSig] int InitNew();
}

/// <summary>IPersistStorage 调用侧。</summary>
[ComImport]
[Guid("0000010a-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPersistStorageCaller
{
    [PreserveSig] int GetClassID(out Guid pClassID);
    [PreserveSig] int IsDirty();
    [PreserveSig] int InitNew();
    [PreserveSig] int Load(IntPtr pStg);
    [PreserveSig] int Save(IntPtr pStg, [MarshalAs(UnmanagedType.Bool)] bool fRelease);
    [PreserveSig] int SaveCompleted(IntPtr pStg);
    [PreserveSig] int HandsOffStorage();
}

/// <summary>IOleInPlaceObject 调用侧（用于随容器尺寸调整控件矩形）。</summary>
[ComImport]
[Guid("00000113-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOleInPlaceObjectCaller
{
    [PreserveSig] int GetWindow(out IntPtr phwnd);
    [PreserveSig] int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool fEnterMode);
    [PreserveSig] int InPlaceDeactivate();                                   // slot 5
    [PreserveSig] int UIDeactivate();                                        // 6
    [PreserveSig] int SetObjectRects(ref NativeMethods.RECT lprcPosRect, ref NativeMethods.RECT lprcClipRect); // 7
    [PreserveSig] int ReactivateAndUndo();                                   // 8
}

// ============================================================
// 实现侧（非 ComImport，由宿主对象实现，供 OCX 回调）
// ============================================================

/// <summary>IOleClientSite —— 控件的客户站点。</summary>
[ComVisible(true)]
[Guid("00000118-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOleClientSiteSink
{
    [PreserveSig] int SaveObject();
    [PreserveSig] int GetMoniker(uint dwAssign, uint dwWhichMoniker, out IntPtr ppmk);
    [PreserveSig] int GetContainer(out IntPtr ppContainer);
    [PreserveSig] int ShowObject();
    [PreserveSig] int OnShowWindow([MarshalAs(UnmanagedType.Bool)] bool fShow);
    [PreserveSig] int RequestNewObjectLayout();
}

/// <summary>IOleWindow —— IOleInPlaceSite/Frame/UIWindow 的基接口，控件可能单独 QI 它。</summary>
[ComVisible(true)]
[Guid("00000114-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOleWindowSink
{
    [PreserveSig] int GetWindow(out IntPtr phwnd);
    [PreserveSig] int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool fEnterMode);
}

/// <summary>IOleInPlaceSite —— 就地激活站点。</summary>
[ComVisible(true)]
[Guid("00000119-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOleInPlaceSiteSink
{
    [PreserveSig] int GetWindow(out IntPtr phwnd);
    [PreserveSig] int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool fEnterMode);
    [PreserveSig] int CanInPlaceActivate();
    [PreserveSig] int OnInPlaceActivate();
    [PreserveSig] int OnUIActivate();
    [PreserveSig]
    int GetWindowContext(out IOleInPlaceFrameSink ppFrame,
        out IOleInPlaceUIWindowSink ppDoc,
        out NativeMethods.RECT lprcPosRect,
        out NativeMethods.RECT lprcClipRect,
        ref NativeMethods.OLEINPLACEFRAMEINFO lpFrameInfo);
    [PreserveSig] int Scroll(NativeMethods.SIZEL scrollExtant);
    [PreserveSig] int OnUIDeactivate([MarshalAs(UnmanagedType.Bool)] bool fUndoable);
    [PreserveSig] int OnInPlaceDeactivate();
    [PreserveSig] int DiscardUndoState();
}

/// <summary>IOleInPlaceFrame —— 最小实现（菜单/加速器集成对 RDP 无意义）。</summary>
[ComVisible(true)]
[Guid("00000116-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOleInPlaceFrameSink
{
    [PreserveSig] int GetWindow(out IntPtr phwnd);
    [PreserveSig] int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool fEnterMode);
    [PreserveSig] int GetBorder(out NativeMethods.RECT lprectBorder);
    [PreserveSig] int RequestBorderSpace(IntPtr pborderwidths);
    [PreserveSig] int SetBorderSpace(IntPtr pborderwidths);
    [PreserveSig]
    int SetActiveObject(IntPtr pActiveObject,
        [MarshalAs(UnmanagedType.LPWStr)] string pszObjName);
    [PreserveSig] int InsertMenus(IntPtr hmenuShared, IntPtr lpMenuWidths);
    [PreserveSig] int SetMenu(IntPtr hmenuShared, IntPtr holemenu, IntPtr hwndActiveObject);
    [PreserveSig] int RemoveMenus(IntPtr hmenuShared);
    [PreserveSig] int SetStatusText([MarshalAs(UnmanagedType.LPWStr)] string pszStatusText);
    [PreserveSig] int EnableModeless([MarshalAs(UnmanagedType.Bool)] bool fEnable);
    [PreserveSig] int TranslateAccelerator(ref NativeMethods.MSG pmsg, ushort wID);
}

/// <summary>IOleInPlaceUIWindow —— 最小实现（顶层文档窗口语义对 RDP 无意义）。</summary>
[ComVisible(true)]
[Guid("00000115-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOleInPlaceUIWindowSink
{
    [PreserveSig] int GetWindow(out IntPtr phwnd);
    [PreserveSig] int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool fEnterMode);
    [PreserveSig] int GetBorder(out NativeMethods.RECT lprectBorder);
    [PreserveSig] int RequestBorderSpace(IntPtr pborderwidths);
    [PreserveSig] int SetBorderSpace(IntPtr pborderwidths);
    [PreserveSig]
    int SetActiveObject(IntPtr pActiveObject,
        [MarshalAs(UnmanagedType.LPWStr)] string pszObjName);
}

/// <summary>IOleControlSite —— 标准容器（如 AxHost）都会实现；mstscax 的 DoVerb 疑似依赖对该接口的 QI。</summary>
[ComVisible(true)]
[Guid("B196B289-BAB4-101A-B69C-00AA00341D07")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOleControlSiteSink
{
    [PreserveSig] int OnControlInfoChanged();
    [PreserveSig] int LockInPlaceActive([MarshalAs(UnmanagedType.Bool)] bool fLock);
    [PreserveSig] int GetExtendedControl(out IntPtr ppDisp);
    [PreserveSig] int TransformCoords(IntPtr pPtlHimetric, IntPtr pPtfContainer, uint dwFlags);
    [PreserveSig] int TranslateAccelerator(IntPtr pMsg, uint grfModifiers);
    [PreserveSig] int OnFocus([MarshalAs(UnmanagedType.Bool)] bool fGotFocus);
    [PreserveSig] int ShowPropertyFrame();
}

/// <summary>ISimpleFrameSite —— AxHost 站点实现的接口之一（IID/方法序来自 WinForms 反射）。</summary>
[ComVisible(true)]
[Guid("742B0E01-14E6-101B-914E-00AA00300CAB")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ISimpleFrameSiteSink
{
    [PreserveSig] int PreMessageFilter(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref IntPtr plResult, ref int pdwCookie);
    [PreserveSig] int PostMessageFilter(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref IntPtr lpResult, int dwCookie);
}

/// <summary>IVBGetControl —— AxHost 站点实现的接口之一（VB 容器语义）。</summary>
[ComVisible(true)]
[Guid("40A050A0-3C31-101B-A82E-08002B2B2337")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IVBGetControlSink
{
    [PreserveSig] int EnumControls(int dwOleContF, int dwWhich, out IntPtr ppenum);
}

/// <summary>IGetVBAObject —— AxHost 站点实现的接口之一（VB 容器语义）。</summary>
[ComVisible(true)]
[Guid("91733A60-3F4C-101B-A3F6-00AA0034E4E9")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IGetVBAObjectSink
{
    [PreserveSig] int GetObject(ref Guid riid, IntPtr rval, int dwReserved);
}

/// <summary>
/// IDispatch（IID 00020400，vtable 布局 = IUnknown + 4 个 dispatch 方法）。
/// mstscax 在 SetClientSite/QuickActivate 时会对站点 QI IDispatch，拿不到会直接拒绝 DoVerb。
/// 显式实现该接口可绕过 .NET CCW 对私有类型的 IDispatch 可见性限制。
/// </summary>
[ComVisible(true)]
[Guid("00020400-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IDispatchSink
{
    [PreserveSig] int GetTypeInfoCount(out uint pctinfo);
    [PreserveSig] int GetTypeInfo(uint iTInfo, uint lcid, out IntPtr ppTInfo);
    [PreserveSig] int GetIDsOfNames(ref Guid riid, IntPtr rgszNames, uint cNames, uint lcid, IntPtr rgDispId);
    [PreserveSig]
    int Invoke(int dispIdMember, ref Guid riid, uint lcid, ushort wFlags,
        IntPtr pDispParams, IntPtr pVarResult, IntPtr pExcepInfo, IntPtr puArgErr);
}

/// <summary>IPropertyNotifySink —— QuickActivate 需要容器站点提供。</summary>
[ComVisible(true)]
[Guid("9bfbbc02-eff1-101a-84ed-00aa00341d07")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPropertyNotifySinkSink
{
    [PreserveSig] int OnChanged(int dispID);
    [PreserveSig] int OnRequestEdit(int dispID);
}

/// <summary>IPersistPropertyBag 调用侧（AxHost Depersist 的首选之一）。</summary>
[ComImport]
[Guid("37d84f60-42cb-11ce-8135-00aa004bb851")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPersistPropertyBagCaller
{
    [PreserveSig] int GetClassID(out Guid pClassID);
    [PreserveSig] int InitNew();
    [PreserveSig] int Load(IntPtr pPropBag, IntPtr pErrorLog);
    [PreserveSig]
    int Save(IntPtr pPropBag, [MarshalAs(UnmanagedType.Bool)] bool fClearDirty,
        [MarshalAs(UnmanagedType.Bool)] bool fSaveAllProperties);
}

/// <summary>IQuickActivate 调用侧（AxHost 激活序列的第一步）。</summary>
[ComImport]
[Guid("cf51ed10-62fe-11cf-bf86-00a0c9034836")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IQuickActivateCaller
{
    [PreserveSig] int QuickActivate(ref NativeMethods.QACONTAINER pQaContainer, ref NativeMethods.QACONTROL pQaControl);
    [PreserveSig] int SetContentExtent(ref NativeMethods.SIZEL pSizel);
    [PreserveSig] int GetContentExtent(out NativeMethods.SIZEL pSizel);
}

/// <summary>IOleControl 调用侧（FreezeEvents 用于 Depersist 期间挂起 OnChanged）。</summary>
[ComImport]
[Guid("B196B288-BAB4-101A-B69C-00AA00341D07")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOleControlCaller
{
    [PreserveSig] int GetControlInfo(IntPtr pCI);
    [PreserveSig] int OnMnemonic(IntPtr pMsg);
    [PreserveSig] int OnAmbientPropertyChange(int dispID);
    [PreserveSig] int FreezeEvents([MarshalAs(UnmanagedType.Bool)] bool bFreeze);
    [PreserveSig] int GetMiscStatus(uint dwAspect, out uint pdwStatus);
}

/// <summary>IOleControl —— 控件桥接回调的最小实现。</summary>
[ComVisible(true)]
[Guid("B196B288-BAB4-101A-B69C-00AA00341967")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOleControlSink
{
    [PreserveSig] int GetMiscStatus(uint dwAspect, out uint pdwStatus);
    [PreserveSig] int FreezeAdvise();
    [PreserveSig] int UnfreezeAdvise();
    [PreserveSig] int OnAmbientPropertyChange(int dispID);
    [PreserveSig] int OnFrameWindowActivate([MarshalAs(UnmanagedType.Bool)] bool fActivate);
    [PreserveSig] int OnDocWindowActivate([MarshalAs(UnmanagedType.Bool)] bool fActivate);
    [PreserveSig]
    int ResizeBorder(ref NativeMethods.RECT lprcBorder, IntPtr pUIWindow,
        [MarshalAs(UnmanagedType.Bool)] bool fFrameResize);
    [PreserveSig] int EnableModeless([MarshalAs(UnmanagedType.Bool)] bool fEnable);
}

