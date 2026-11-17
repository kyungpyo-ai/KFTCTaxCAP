using System;
using CommunityToolkit.Mvvm.Input;

namespace KFTCTaxCAP.ViewModels;

/// <summary>트레이 우클릭 메뉴를 열 때의 앱 상태(PRD_WPF.md §3.6, 2026-10-16).</summary>
public enum TrayMenuState
{
    Idle,
    PaymentInProgress,
    ReaderSetupOpen,
    ShopSetupOpen,

    /// <summary>업데이트 창이 열려 있음(Phase 48, 2026-11-03 사용자 결정) — 설정 창이 열렸을 때와 같이 설정·결제 항목을 잠근다.
    /// 트레이 메뉴에 업데이트 항목은 없으므로 "열림" 표시 대상은 없고, "열기"를 누르면 업데이트 창이 앞으로 온다(HomeWindow).</summary>
    UpdateOpen,
}

/// <summary>트레이 메뉴 항목 선택 결과 — 실제 창 복원/오픈/종료는 View(HomeWindow)가 한다.</summary>
public enum TrayMenuAction
{
    Open,
    ReaderSetup,
    ShopSetup,
    PaymentScreen,
    Exit,
}

/// <summary>
/// 트레이 우클릭 메뉴(Views/TrayMenuWindow.xaml)의 ViewModel. 메뉴를 열 때마다 새로 만들며, 그 순간의
/// 상태로 헤더 문구와 항목 잠금을 정한다(PRD_WPF.md §3.6).
/// <list type="bullet">
/// <item>설정창이 열려 있으면: 그 설정 항목은 "열림" 표시(누르면 그 창을 앞으로), 다른 설정 항목은 잠근다 —
///   홈 화면에서는 설정창이 모달이라 다른 설정창을 열 수 없는 것과 같은 결과.</item>
/// <item>결제 진행 중이면: 두 설정 항목을 잠근다(홈 화면 카드도 이때 열리지 않는다).</item>
/// <item>결제(결제 화면): 설정창이 열려 있으면 잠근다(홈에서도 설정창이 모달이라 못 누른다). 결제 진행 중에는
///   누를 수 있다(홈 카드와 같음). 결제 화면이 이미 열려 있으면 "열림" 표시, 누르면 그 창을 앞으로.</item>
/// </list>
/// </summary>
public sealed partial class TrayMenuViewModel
{
    public TrayMenuViewModel(TrayMenuState state, bool isPaymentScreenOpen = false)
    {
        State = state;
        IsPaymentScreenOpen = isPaymentScreenOpen;
    }

    public TrayMenuState State { get; }

    public string StatusText => State switch
    {
        TrayMenuState.PaymentInProgress => "결제 진행 중",
        TrayMenuState.ReaderSetupOpen => "리더기 설정 중",
        TrayMenuState.ShopSetupOpen => "가맹점 설정 중",
        TrayMenuState.UpdateOpen => "업데이트 중",
        _ => "실행 중",
    };

    /// <summary>헤더 점 색 — 평상시 초록, 결제·설정 중 파랑.</summary>
    public bool IsIdle => State == TrayMenuState.Idle;

    public bool IsReaderSetupEnabled => State is TrayMenuState.Idle or TrayMenuState.ReaderSetupOpen;
    public bool IsShopSetupEnabled => State is TrayMenuState.Idle or TrayMenuState.ShopSetupOpen;
    public bool IsReaderSetupOpen => State == TrayMenuState.ReaderSetupOpen;
    public bool IsShopSetupOpen => State == TrayMenuState.ShopSetupOpen;
    public bool IsPaymentScreenEnabled => State is TrayMenuState.Idle or TrayMenuState.PaymentInProgress;
    public bool IsPaymentScreenOpen { get; }

    /// <summary>결제 "열림" 표시 — 잠긴 상태(설정창이 열려 있음)에서는 누를 수 없으니 표시하지 않는다.</summary>
    public bool ShowPaymentScreenBadge => IsPaymentScreenOpen && IsPaymentScreenEnabled;

    public event EventHandler<TrayMenuAction>? ActionRequested;

    [RelayCommand]
    private void Open() => ActionRequested?.Invoke(this, TrayMenuAction.Open);

    [RelayCommand(CanExecute = nameof(IsReaderSetupEnabled))]
    private void ReaderSetup() => ActionRequested?.Invoke(this, TrayMenuAction.ReaderSetup);

    [RelayCommand(CanExecute = nameof(IsShopSetupEnabled))]
    private void ShopSetup() => ActionRequested?.Invoke(this, TrayMenuAction.ShopSetup);

    [RelayCommand(CanExecute = nameof(IsPaymentScreenEnabled))]
    private void PaymentScreen() => ActionRequested?.Invoke(this, TrayMenuAction.PaymentScreen);

    /// <summary>2026-11-17 P51-5 전 최종 점검 #6(사용자 확정: 트레이 항목 잠금) — 결제 진행 중에는 종료를 잠근다. 종료하면 POS가
    /// 응답을 받지 못하고 VAN 승인 결과도 저장되지 않는다. 안내 알림은 결제 알림창(Topmost) 뒤에 가려지므로 띄우지 않는다.</summary>
    public bool IsExitEnabled => State != TrayMenuState.PaymentInProgress;

    [RelayCommand(CanExecute = nameof(IsExitEnabled))]
    private void Exit() => ActionRequested?.Invoke(this, TrayMenuAction.Exit);
}
