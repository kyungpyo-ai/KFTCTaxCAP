using System.Collections.Generic;
using System.Linq;
using KFTCTaxCAP.Services.Diagnostics;

namespace KFTCTaxCAP.Services.Reader
{
    /// <summary>
    /// 리더기 펌웨어 ④ 완료 보고의 앱 수명 보관소(docs/reader_update/development_plan.md 계약 C22, PRD §4.1 ④ — 사용자 확정 2026-12-10, CP2 L-2).
    /// <list type="bullet">
    /// <item>리더기 번호별로 보고기 하나만 둔다. 같은 리더기의 새 보고기가 들어오면 이전 것을 <see cref="ReaderFirmwareConfirmReporter.Stop"/>한다(마지막 버전만 보고).</item>
    /// <item>업데이트 창을 닫아도(서비스 <c>Dispose</c>) 멈추지 않는다 — KFTCTaxCAP이 종료될 때 <see cref="StopAll"/>(App.OnExit).</item>
    /// <item>디스크에 남기지 않는다 — 재시작하면 못 보낸 ④는 버려지고 멈춤 로그만 남는다.</item>
    /// </list>
    /// 운영은 <see cref="Shared"/> 하나를 쓴다(앱 업데이트 ④ 보고기처럼 App이 수명을 끝낸다). 하네스는 서로 섞이지 않게 새 인스턴스를 넣는다
    /// (<see cref="ReaderFirmwareUpdateOptions.ConfirmHolder"/>). 앱 업데이트의 <c>UpdateConfirmReporter</c>·<c>UpdatePendingStore</c>와는 무관하다.
    /// </summary>
    internal sealed class ReaderFirmwareConfirmHolder
    {
        /// <summary>앱 수명 보관소(운영).</summary>
        internal static ReaderFirmwareConfirmHolder Shared { get; } = new();

        private readonly object _gate = new();
        private readonly Dictionary<int, ReaderFirmwareConfirmReporter> _byReader = new();

        /// <summary>리더기 <paramref name="readerNumber"/>의 보고기를 맡긴다 — 이전 것이 있으면 멈춘다. 보고기 시작은 호출자가 한다.</summary>
        internal void Adopt(int readerNumber, ReaderFirmwareConfirmReporter reporter)
        {
            ReaderFirmwareConfirmReporter? previous;
            lock (_gate)
            {
                _byReader.TryGetValue(readerNumber, out previous);
                _byReader[readerNumber] = reporter;
            }

            if (previous is not null && !ReferenceEquals(previous, reporter))
                previous.Stop($"리더기{readerNumber}을(를) 다시 업데이트해 새 ④(버전 {reporter.TargetVerCode})로 대체");
        }

        /// <summary>리더기 <paramref name="readerNumber"/>의 현재 보고기(없으면 null).</summary>
        internal ReaderFirmwareConfirmReporter? Get(int readerNumber)
        {
            lock (_gate)
                return _byReader.TryGetValue(readerNumber, out ReaderFirmwareConfirmReporter? r) ? r : null;
        }

        /// <summary>전부 멈춘다(앱 종료). 기다리지 않는다. 여러 번 불러도 된다.</summary>
        internal void StopAll(string reason)
        {
            List<KeyValuePair<int, ReaderFirmwareConfirmReporter>> all;
            lock (_gate)
            {
                all = _byReader.ToList();
                _byReader.Clear();
            }

            foreach (KeyValuePair<int, ReaderFirmwareConfirmReporter> kv in all)
            {
                bool running = kv.Value.Completion is { IsCompleted: false };
                if (running)
                    FileLogger.Info(LogCategory.Reader, $"[리더기{kv.Key} 펌웨어] ④ 보관소 정리 — {reason}, 아직 보고하지 못한 버전 {kv.Value.TargetVerCode}의 재전송을 멈춤");
                kv.Value.Stop(reason);
            }
        }
    }
}
