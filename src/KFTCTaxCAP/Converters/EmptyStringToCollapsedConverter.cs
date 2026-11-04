using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace KFTCTaxCAP.Converters;

/// <summary>
/// Phase 48(docs/app_update/development_plan.md P48-2) — 빈 문자열(null 포함)이면 <see cref="Visibility.Collapsed"/>, 아니면
/// <see cref="Visibility.Visible"/>. 업데이트 창·로딩창에서 "값이 있을 때만 보이는" 조각(진행률 %·용량, 섹션 보조 문구, 입력칸 안내 등)에
/// 쓴다 — ViewModel에 같은 뜻의 bool을 줄줄이 두지 않으려고.
/// </summary>
public sealed class EmptyStringToCollapsedConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
