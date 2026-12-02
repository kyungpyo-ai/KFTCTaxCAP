using System;
using System.Collections.Generic;
using System.Linq;
using KFTCTaxCAP.Protocol.Pos;
using KFTCTaxCAP.Protocol.Pos.Schemas;
using KFTCTaxCAP.Services.Payment;
using KFTCTaxCAP.Services.Reader;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>자가진단 판정 델리게이트(호출 하네스의 <c>Check</c>를 그대로 넘긴다).</summary>
internal delegate void SelfCheck(string name, bool ok, string? detail = null);

/// <summary>
/// Phase 53(docs/payment_relay/development_plan.md P53-1/P53-2) 자가진단 — 리더기 상태 확인 전문 <c>999998</c>의
/// 스키마·응답 조립 바이트(P53-1)를 소켓·리더기 없이 확인한다. P53-5부터 호출처가 나뉜다 — <see cref="RunTelegramChecks"/>·
/// <see cref="RunLiteralLocationChecks"/>는 <c>--payment-flow-test</c>(<c>PaymentFlowTestScenarios.ReaderStatus.cs</c>),
/// <see cref="RunMapperChecks"/>는 응답 코드 표와 함께 <see cref="ResponseCodeSelfTest"/>(<c>--response-code-test</c>). 각 함수는 한 하네스에서만
/// 불린다(중복 실행 없음). 판정·로그는 호출자의 <c>check</c> 델리게이트가 맡는다.
/// </summary>
internal static class ReaderStatusInquirySelfTest
{
    /// <summary>P53-1 — 스키마 POSITION 표(PRD §19.4)와 <see cref="ReaderStatusInquiryResponseTelegram.Build"/>/<see
    /// cref="ReaderStatusInquiryResponseTelegram.BuildFailure"/> 바이트.</summary>
    internal static void RunTelegramChecks(SelfCheck check)
    {
        RunSchemaChecks(check);
        RunBuildChecks(check);
        RunBuildFailureChecks(check);
    }

    /// <summary>P53-2 — <see cref="PosResultCodeMapper.ToReaderStatusCode"/> 단위 확인 + 카드리딩 매핑 회귀(표를 공유로 뽑은 뒤에도 값이 같은지).</summary>
    internal static void RunMapperChecks(SelfCheck check)
    {
        void Eq(string name, string expected, string actual) =>
            check(name, string.Equals(expected, actual, StringComparison.Ordinal), $"기대=\"{expected}\" 실제=\"{actual}\"");

        Eq("상태 코드 Success 00 → R00", "R00", PosResultCodeMapper.ToReaderStatusCode(StatusCommandOutcome.Success("00", "A", "M")));
        Eq("상태 코드 Success 08 → R08", "R08", PosResultCodeMapper.ToReaderStatusCode(StatusCommandOutcome.Success("08", "A", "M")));
        Eq("상태 코드 BusinessFailure 13 → R13", "R13", PosResultCodeMapper.ToReaderStatusCode(StatusCommandOutcome.BusinessFailure("13", "A", "M")));
        Eq("상태 코드 BusinessFailure 01 → R01", "R01", PosResultCodeMapper.ToReaderStatusCode(StatusCommandOutcome.BusinessFailure("01", "A", "M")));
        Eq("상태 코드 DLL PORT_OPEN_FAIL → R28", "R28",
            PosResultCodeMapper.ToReaderStatusCode(StatusCommandOutcome.DllCallFailure(-5, "READER_ERR_PORT_OPEN_FAIL", "d")));
        Eq("상태 코드 DLL PORT_NOT_OPEN → R24", "R24",
            PosResultCodeMapper.ToReaderStatusCode(StatusCommandOutcome.DllCallFailure(-1, "READER_ERR_PORT_NOT_OPEN", "d")));
        Eq("상태 코드 미지정 DLL → R31", "R31",
            PosResultCodeMapper.ToReaderStatusCode(StatusCommandOutcome.DllCallFailure(-99, "READER_ERR_INTERNAL", "d")));
        Eq("상태 코드 CommunicationError → R30", "R30", PosResultCodeMapper.ToReaderStatusCode(StatusCommandOutcome.CommunicationError("d")));
        Eq("상태 코드 Timeout → R33", "R33", PosResultCodeMapper.ToReaderStatusCode(StatusCommandOutcome.Timeout("d")));
        Eq("ReaderStatusNoResponseCode = R33", "R33", PosResultCodeMapper.ReaderStatusNoResponseCode);

        bool badLengthThrows;
        try
        {
            PosResultCodeMapper.ToReaderStatusCode(StatusCommandOutcome.BusinessFailure("1", "A", "M"));
            badLengthThrows = false;
        }
        catch (ArgumentException)
        {
            badLengthThrows = true;
        }
        check("상태 코드 응답코드 2자리 아님 → ArgumentException", badLengthThrows);

        // 카드리딩 매핑 회귀 — 공유 표로 옮긴 뒤에도 같은 값(R24~R29/R31·R30·R13), 리더기 Timeout은 여전히 예외(E02 경로 강제).
        var cardDll = new (string Name, string Code)[]
        {
            ("READER_ERR_PORT_NOT_OPEN", "R24"), ("READER_ERR_SEND_FAIL", "R25"), ("READER_ERR_BUSY", "R26"),
            ("READER_ERR_PORT_NOT_FOUND", "R27"), ("READER_ERR_PORT_OPEN_FAIL", "R28"), ("READER_ERR_COMMAND_NOT_ALLOWED", "R29"),
            ("READER_ERR_PORT_CONFIG_FAIL", "R31"), ("READER_ERR_INVALID_ARGUMENT", "R31"),
        };
        foreach (var (name, code) in cardDll)
        {
            Eq($"카드리딩 DLL {name} → {code}(회귀)", code,
                PosResultCodeMapper.ToTelegramCode(CardReadCommandOutcome.DllCallFailure(-1, name, "d")));
            Eq($"상태 코드 DLL {name} → {code}(카드리딩과 같은 표)", code,
                PosResultCodeMapper.ToReaderStatusCode(StatusCommandOutcome.DllCallFailure(-1, name, "d")));
        }
        Eq("카드리딩 CommunicationError → R30(회귀)", "R30", PosResultCodeMapper.ToTelegramCode(CardReadCommandOutcome.CommunicationError("d")));
        Eq("카드리딩 BusinessFailure 13 → R13(회귀)", "R13", PosResultCodeMapper.ToTelegramCode(CardReadCommandOutcome.BusinessFailure("13")));

        bool cardTimeoutThrows;
        try
        {
            PosResultCodeMapper.ToTelegramCode(CardReadCommandOutcome.Timeout("d"));
            cardTimeoutThrows = false;
        }
        catch (ArgumentException)
        {
            cardTimeoutThrows = true;
        }
        check("카드리딩 리더기 Timeout은 여전히 예외(E02 경로, 회귀)", cardTimeoutThrows);
    }

    /// <summary>
    /// P53-2 — 리터럴 위치 검사(<c>PaymentFlowTestScenarios.Scenario25</c> 방식). <c>"R33"</c>은 <c>Services/Payment/</c>에서
    /// <c>PosResultCodeMapper.cs</c>에만, 999998 거래구분 리터럴은 앱 소스 전체에서 <c>ReaderStatusInquirySchema.cs</c>에만 있어야 한다.
    /// 소스 트리가 없는 실행 위치면 건너뛴다(실패로 치지 않는다).
    /// </summary>
    internal static void RunLiteralLocationChecks(SelfCheck check)
    {
        string projectDir = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", ".."));
        string paymentDir = System.IO.Path.Combine(projectDir, "Services", "Payment");
        if (!System.IO.Directory.Exists(paymentDir))
        {
            FileLogger.Info("[payment-flow-test][SKIP] 리터럴 위치 검사 — 소스 디렉터리를 찾을 수 없어 건너뜀");
            return;
        }

        // 검사 문자열을 상수에서 조립한다 — 이 파일 자신에 리터럴이 생기지 않게.
        string r33Literal = "\"" + PosResultCodeMapper.ReaderStatusNoResponseCode + "\"";
        string txTypeLiteral = "\"" + ReaderStatusInquirySchema.FixedTransactionType + "\"";

        var r33Offenders = System.IO.Directory.GetFiles(paymentDir, "*.cs", System.IO.SearchOption.TopDirectoryOnly)
            .Where(f => System.IO.Path.GetFileName(f) != "PosResultCodeMapper.cs")
            .Where(f => System.IO.File.ReadAllText(f).IndexOf(r33Literal, StringComparison.Ordinal) >= 0)
            .Select(System.IO.Path.GetFileName)
            .ToList();
        check("\"R33\" 리터럴은 Services/Payment/에서 PosResultCodeMapper.cs에만", r33Offenders.Count == 0, string.Join(", ", r33Offenders));

        bool mapperHasR33 = System.IO.File.ReadAllText(System.IO.Path.Combine(paymentDir, "PosResultCodeMapper.cs"))
            .IndexOf(r33Literal, StringComparison.Ordinal) >= 0;
        check("\"R33\" 리터럴이 PosResultCodeMapper.cs에 있음", mapperHasR33);

        var txOffenders = EnumerateSourceFiles(projectDir)
            .Where(f => System.IO.Path.GetFileName(f) != "ReaderStatusInquirySchema.cs")
            .Where(f => System.IO.File.ReadAllText(f).IndexOf(txTypeLiteral, StringComparison.Ordinal) >= 0)
            .Select(f => f.Substring(projectDir.Length).TrimStart(System.IO.Path.DirectorySeparatorChar))
            .ToList();
        check("999998 거래구분 리터럴은 앱 소스에서 ReaderStatusInquirySchema.cs에만", txOffenders.Count == 0, string.Join(", ", txOffenders));
    }

    // ------------------------------------------------------------------ 스키마

    private static void RunSchemaChecks(SelfCheck check)
    {
        PosTelegramSchema response = ReaderStatusInquirySchema.ResponseSchema;
        check("999998 응답 스키마 총 128", response.TotalLength == 128, response.TotalLength.ToString());

        // PRD §19.4 표 그대로(번호, POSITION, 길이) — 전부 AN, 원캡 SET.
        var expected = new (int Number, int Position, int Length)[]
        {
            (14, 70, 3), (15, 73, 16), (16, 89, 10), (17, 99, 3), (18, 102, 16), (19, 118, 10),
        };
        foreach (var (number, position, length) in expected)
        {
            PosField field = response[number];
            check($"999998 응답 #{number} POSITION {position} AN{length}",
                field.Position == position && field.Length == length && field.Type == PosFieldType.AN
                    && field.Owners.HasFlag(PosFieldOwner.OneCap),
                $"POSITION={field.Position} 길이={field.Length} 유형={field.Type} SET={field.Owners}");
        }

        // POSITION 연속성(공통부 0~70 + 정보부 70~128) — 스키마 생성자도 검증하지만 여기서 다시 독립적으로 확인한다.
        int cursor = 0;
        bool contiguous = true;
        foreach (PosField field in response.Fields)
        {
            if (field.Position != cursor)
                contiguous = false;
            cursor = field.EndPosition;
        }
        check("999998 응답 POSITION 연속·끝 128", contiguous && cursor == 128, $"끝={cursor}");

        bool resolved = PosSchemaRegistry.TryResolve(ReaderStatusInquirySchema.FixedTransactionType, out PosTelegramSchema? request);
        check("999998 요청 스키마 레지스트리 등록·총 70",
            resolved && request is not null && request.TotalLength == 70 && request.Fields.Count == 13,
            $"resolved={resolved} 길이={request?.TotalLength} 필드={request?.Fields.Count}");

        check("999998 응답 #3 kiosk|원캡 · #7 원캡 · #9 kiosk",
            response[3].Owners == (PosFieldOwner.Kiosk | PosFieldOwner.OneCap)
                && response[7].Owners == PosFieldOwner.OneCap
                && response[9].Owners == PosFieldOwner.Kiosk);
    }

    // ------------------------------------------------------------------ Build

    private static void RunBuildChecks(SelfCheck check)
    {
        PosRequestTelegram request = CreateRequest(managementNumber: "MGMT00000001");
        byte[] requestBody = request.Telegram.ToBody();

        var reader1 = new ReaderStatusSlot("R00", "KFTC-READER0" + "1234", "ABC1Y6####");
        var reader2 = new ReaderStatusSlot("R33", string.Empty, string.Empty);
        ReaderStatusInquiryResponseTelegram response = ReaderStatusInquiryResponseTelegram.Build(request, "000", reader1, reader2);
        byte[] body = response.BodyForLog();

        check("Build 길이 128", body.Length == 128, body.Length.ToString());
        check("Build 공통부 echo(#3·#7 제외)", EchoesHeaderExcept3And7(requestBody, body));
        check("Build #3 = 0210", Ascii(body, 6, 4) == "0210", Ascii(body, 6, 4));
        check("Build #7 = 000", Ascii(body, 20, 3) == "000", Ascii(body, 20, 3));
        check("Build #14 = R00", Ascii(body, 70, 3) == "R00", Ascii(body, 70, 3));
        check("Build #15 = 인증 식별 번호 원문 16", Ascii(body, 73, 16) == "KFTC-READER01234", Ascii(body, 73, 16));
        check("Build #16 = 모듈 ID 원문 10", Ascii(body, 89, 10) == "ABC1Y6####", Ascii(body, 89, 10));
        check("Build #17 = R33", Ascii(body, 99, 3) == "R33", Ascii(body, 99, 3));
        check("Build #18·#19 space(응답 없음)", AllSpaces(body, 102, 26));
        check("Build 0x00 없음", Array.IndexOf(body, (byte)0) < 0);
        check("Build Read(#7)·Read(#9) 공통부", response.Read(7) == "000" && response.Read(9) == "MGMT00000001",
            $"#7={response.Read(7)} #9={response.Read(9)}");
        check("Build RedactionTransactionTypeCode = 999998",
            response.RedactionTransactionTypeCode == ReaderStatusInquirySchema.FixedTransactionType);

        byte[] frame = response.ToFrame();
        check("Build ToFrame = \"0128\" + 본문", frame.Length == 132 && Ascii(frame, 0, 4) == "0128" && frame.Skip(4).SequenceEqual(body),
            $"길이={frame.Length} 머리={Ascii(frame, 0, 4)}");

        // 미사용 리더기1 + NUL 섞인 원문 리더기2 → 리더기1 전부 space, NUL은 space로.
        var nulReader = new ReaderStatusSlot("R08", "AUTH\0\0\0\0\0\0\0\0\0\0\0\0", "MOD\0\0\0\0\0\0\0");
        ReaderStatusInquiryResponseTelegram unusedResponse =
            ReaderStatusInquiryResponseTelegram.Build(CreateRequest(managementNumber: string.Empty), "000", ReaderStatusSlot.Unused, nulReader);
        byte[] unusedBody = unusedResponse.BodyForLog();
        check("Build 리더기1 미사용 → #14~#16 space", AllSpaces(unusedBody, 70, 29));
        check("Build 리더기2 #17 = R08", Ascii(unusedBody, 99, 3) == "R08", Ascii(unusedBody, 99, 3));
        check("Build 원문 NUL → space(0x00 없음)",
            Array.IndexOf(unusedBody, (byte)0) < 0 && Ascii(unusedBody, 102, 16) == "AUTH            " && Ascii(unusedBody, 118, 10) == "MOD       ",
            $"#18=\"{Ascii(unusedBody, 102, 16)}\" #19=\"{Ascii(unusedBody, 118, 10)}\"");
        check("Build #9 빈 요청 → 응답 #9 space", AllSpaces(unusedBody, 35, 12));
    }

    // ------------------------------------------------------------------ BuildFailure

    private static void RunBuildFailureChecks(SelfCheck check)
    {
        foreach (string code in new[] { "E03", "E04", "E99" })
        {
            PosRequestTelegram request = CreateRequest(managementNumber: "MGMT00000002");
            byte[] requestBody = request.Telegram.ToBody();
            ReaderStatusInquiryResponseTelegram response = ReaderStatusInquiryResponseTelegram.BuildFailure(request, code);
            byte[] body = response.BodyForLog();

            check($"BuildFailure {code} 길이 128", body.Length == 128, body.Length.ToString());
            check($"BuildFailure {code} 공통부 echo·#3=0210·#7={code}",
                EchoesHeaderExcept3And7(requestBody, body) && Ascii(body, 6, 4) == "0210" && Ascii(body, 20, 3) == code,
                $"#3={Ascii(body, 6, 4)} #7={Ascii(body, 20, 3)}");
            check($"BuildFailure {code} 정보부 전부 space", AllSpaces(body, 70, 58));
        }
    }

    // ------------------------------------------------------------------ 도우미

    /// <summary>999998 요청(70바이트)을 POS가 보내는 모양으로 만들어 실제 파서(<see cref="PosRequestTelegram.Parse"/>)로 통과시킨다.</summary>
    internal static PosRequestTelegram CreateRequest(string managementNumber)
    {
        PosTelegramSchema schema = ReaderStatusInquirySchema.CreateRequest();
        PosTelegram telegram = PosTelegram.CreateEmpty(schema);
        telegram.Write(1, "IGN");
        telegram.Write(2, "095");
        telegram.Write(3, "0200");
        telegram.Write(4, ReaderStatusInquirySchema.FixedTransactionType);
        telegram.Write(6, "G");
        telegram.Write(8, "261202120000");
        telegram.Write(9, managementNumber);

        PosRequestParseOutcome outcome = PosRequestTelegram.Parse(telegram.ToBody());
        if (!outcome.IsSuccess || outcome.Telegram is null)
            throw new InvalidOperationException($"999998 요청 파싱 실패: {outcome.ErrorCode}");

        return outcome.Telegram;
    }

    private static bool EchoesHeaderExcept3And7(byte[] requestBody, byte[] responseBody)
    {
        for (int i = 0; i < 70; i++)
        {
            bool isField3 = i >= 6 && i < 10;
            bool isField7 = i >= 20 && i < 23;
            if (isField3 || isField7)
                continue;
            if (requestBody[i] != responseBody[i])
                return false;
        }

        return true;
    }

    private static bool AllSpaces(byte[] body, int offset, int length)
    {
        for (int i = offset; i < offset + length; i++)
        {
            if (body[i] != (byte)' ')
                return false;
        }

        return true;
    }

    private static string Ascii(byte[] body, int offset, int length) =>
        PosMessageEncoding.Value.GetString(body, offset, length);

    /// <summary>호출 측 소스 검사(P53-2) 등에서 공유하는 파일 목록 도우미 — 빌드 산출물(bin/obj)은 제외한다.</summary>
    internal static IEnumerable<string> EnumerateSourceFiles(string root) =>
        System.IO.Directory.GetFiles(root, "*.cs", System.IO.SearchOption.AllDirectories)
            .Where(f => f.IndexOf($"{System.IO.Path.DirectorySeparatorChar}bin{System.IO.Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) < 0
                && f.IndexOf($"{System.IO.Path.DirectorySeparatorChar}obj{System.IO.Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) < 0);
}
