using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 59 P59-1(docs/operations/development_plan.md, PRD §7.4.2) — Windows 이벤트 한 건을
/// <c>EventRecord.ToXml()</c> 원문에서 읽어 낸 값. 자가검사의 가짜 원본과 P59-2의 실제 원본(<c>EventLogReader</c>)이
/// <b>같은 파서</b>(<see cref="TryParse"/>)를 쓴다 — 실제 원본만 다른 경로로 해석하면 자가검사가 실제 형식을 보증하지 못한다.
///
/// 이벤트 데이터(<c>EventData/Data</c>)는 Windows 10 이후 이름이 붙어 있고(<c>Data Name='AppName'</c>), Windows 7은
/// 이름 없이 순서로만 온다. 둘 다 그대로 보관하고, 이름 조회가 안 되면 순서로 찾는 것은 호출부(<see cref="GetValue"/>)가 정한다.
/// 값은 <b>가공하지 않는다</b>(앞뒤 공백도 그대로) — 판정 세부에 원래 값을 그대로 넣어야 하기 때문이다.
/// </summary>
internal sealed class WindowsEventEntry
{
    private WindowsEventEntry(string providerName, int eventId, DateTime? timeCreatedLocal, int? processIdOfLogger, IReadOnlyList<WindowsEventDataItem> data)
    {
        ProviderName = providerName;
        EventId = eventId;
        TimeCreatedLocal = timeCreatedLocal;
        LoggerProcessId = processIdOfLogger;
        Data = data;
    }

    /// <summary><c>System/Provider/@Name</c>(예: <c>Application Error</c>, <c>.NET Runtime</c>, <c>Microsoft-Windows-Kernel-Power</c>).</summary>
    public string ProviderName { get; }

    /// <summary><c>System/EventID</c>.</summary>
    public int EventId { get; }

    /// <summary><c>System/TimeCreated/@SystemTime</c>(UTC)을 로컬 시각으로 바꾼 값. 없거나 읽지 못하면 <see langword="null"/>.</summary>
    public DateTime? TimeCreatedLocal { get; }

    /// <summary><c>System/Execution/@ProcessID</c> — 이벤트를 <b>기록한</b> 프로세스. 1000·1001은 WerFault라 죽은 프로세스가 아니고(판정에 쓰지 않는다), .NET Runtime 1026은 죽어 가는 프로세스 자신이다(판정이 pid 대조에 쓴다).</summary>
    public int? LoggerProcessId { get; }

    /// <summary><c>EventData/Data</c> 항목들(원래 순서).</summary>
    public IReadOnlyList<WindowsEventDataItem> Data { get; }

    /// <summary>이름이 붙은 데이터가 하나라도 있으면 <see langword="true"/>(Windows 10 이후 형식).</summary>
    public bool HasNamedData => Data.Any(d => d.Name is not null);

    /// <summary>
    /// 이름으로 찾고(대소문자 무시), 데이터에 이름이 하나도 없으면(Windows 7 형식) <paramref name="positionalIndex"/> 순서 값으로 대신한다.
    /// 둘 다 없으면 <see langword="null"/>.
    /// </summary>
    public string? GetValue(string name, int positionalIndex = -1)
    {
        foreach (WindowsEventDataItem item in Data)
        {
            if (item.Name is not null && string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase))
                return item.Value;
        }

        if (!HasNamedData && positionalIndex >= 0 && positionalIndex < Data.Count)
            return Data[positionalIndex].Value;

        return null;
    }

    /// <summary>
    /// <c>EventRecord.ToXml()</c> 원문 한 건을 읽는다. XML이 깨졌거나 <c>Provider</c>/<c>EventID</c>가 없으면 <see langword="false"/>
    /// (예외를 던지지 않는다). 네임스페이스는 보지 않고 요소의 로컬 이름으로만 찾는다.
    /// </summary>
    public static bool TryParse(string? xml, out WindowsEventEntry? entry)
    {
        entry = null;
        if (string.IsNullOrWhiteSpace(xml))
            return false;

        try
        {
            XDocument doc = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
            XElement? root = doc.Root;
            if (root is null)
                return false;

            XElement? system = Child(root, "System");
            if (system is null)
                return false;

            string? provider = (string?)Child(system, "Provider")?.Attribute("Name");
            string? eventIdText = Child(system, "EventID")?.Value;
            if (provider is null
                || eventIdText is null
                || !int.TryParse(eventIdText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int eventId))
            {
                return false;
            }

            DateTime? timeLocal = ParseSystemTime((string?)Child(system, "TimeCreated")?.Attribute("SystemTime"));

            int? loggerPid = null;
            string? loggerPidText = (string?)Child(system, "Execution")?.Attribute("ProcessID");
            if (loggerPidText is not null
                && int.TryParse(loggerPidText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedPid))
            {
                loggerPid = parsedPid;
            }

            var data = new List<WindowsEventDataItem>();
            XElement? eventData = Child(root, "EventData");
            if (eventData is not null)
            {
                foreach (XElement d in eventData.Elements().Where(e => e.Name.LocalName == "Data"))
                    data.Add(new WindowsEventDataItem((string?)d.Attribute("Name"), d.Value));
            }

            entry = new WindowsEventEntry(provider, eventId, timeLocal, loggerPid, data);
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
        catch (Exception)
        {
            // 원본이 무엇을 주든 파서는 던지지 않는다(판정 경로 전체가 예외 없이 끝나야 한다).
            return false;
        }
    }

    private static XElement? Child(XElement parent, string localName) =>
        parent.Elements().FirstOrDefault(e => e.Name.LocalName == localName);

    /// <summary><c>2026-12-04T00:13:19.8561649Z</c> 형식(UTC) → 로컬. 끝에 <c>Z</c>가 없어도 UTC로 본다(이벤트 로그 SystemTime은 항상 UTC).</summary>
    private static DateTime? ParseSystemTime(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        if (!DateTime.TryParse(
                text!.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTime utc))
        {
            return null;
        }

        return DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();
    }
}

/// <summary>이벤트 데이터 한 항목 — 이름(Windows 7 형식이면 <see langword="null"/>)과 원래 값.</summary>
internal sealed class WindowsEventDataItem
{
    public WindowsEventDataItem(string? name, string value)
    {
        Name = name;
        Value = value;
    }

    public string? Name { get; }

    public string Value { get; }
}
