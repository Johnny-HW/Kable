namespace Kable.Gem.Data;

using System;
using Kable.Gem.Abstractions;
using Kable.Gem.Models;
using Kable.Gem.States;
using Kable.Hsms.Secs2;

public sealed partial class GemVariableRegistry
{
    public const uint ClockSvid = 1001;
    public const uint ControlStateSvid = 1002;
    public const uint PreviousControlStateSvid = 1003;
    public const uint ProcessStateSvid = 1004;
    public const uint PreviousProcessStateSvid = 1005;
    public const uint CommStateSvid = 1006;
    public const uint SpoolStateSvid = 1007;
    public const uint EventsEnabledSvid = 1008;
    public const uint AlarmsEnabledSvid = 1009;
    public const uint AlarmsSetSvid = 1010;

    public const uint EstablishCommTimeoutEcid = 2001;
    public const uint TimeFormatEcid = 2002;
    public const uint MaxSpoolTransmitEcid = 2003;
    public const uint OverwriteSpoolEcid = 2004;
    public const uint DeviceIdEcid = 2005;

    private void RegisterStandardDefaults(GemOptions options, GemStateMachine? sm, GemClockService clock)
    {
        RegisterSvid(ClockSvid, "Clock", SecsItemFormat.Ascii, () => SecsItem.A(clock.FormatTime()));
        RegisterSvid(ControlStateSvid, "ControlState", SecsItemFormat.U1, () => SecsItem.U1((byte)(sm?.ControlState ?? GemControlState.EquipmentOffline)));
        RegisterSvid(PreviousControlStateSvid, "PreviousControlState", SecsItemFormat.U1, () =>
        {
            lock (_sync) { return SecsItem.U1((byte)_previousControlState); }
        });
        RegisterSvid(ProcessStateSvid, "ProcessState", SecsItemFormat.U1, () => SecsItem.U1((byte)(sm?.ProcessState ?? GemProcessState.Init)));
        RegisterSvid(PreviousProcessStateSvid, "PreviousProcessState", SecsItemFormat.U1, () =>
        {
            lock (_sync) { return SecsItem.U1((byte)_previousProcessState); }
        });
        RegisterSvid(CommStateSvid, "CommState", SecsItemFormat.U1, () => SecsItem.U1((byte)(sm?.CommState ?? GemCommState.Disabled)));
        RegisterSvid(SpoolStateSvid, "SpoolState", SecsItemFormat.U1, () => SecsItem.U1((byte)(sm?.SpoolState ?? GemSpoolState.Inactive)));
        RegisterSvid(EventsEnabledSvid, "EventsEnabled", SecsItem.L());
        RegisterSvid(AlarmsEnabledSvid, "AlarmsEnabled", SecsItem.L());
        RegisterSvid(AlarmsSetSvid, "AlarmsSet", SecsItem.L());

        ushort commDelaySeconds = (ushort)Math.Clamp(options.EstablishCommDelay.TotalSeconds, 1, 3600);
        RegisterEcid(
            new GemVariableDefinition(
                EstablishCommTimeoutEcid,
                "EstablishCommunicationsTimeout",
                SecsItemFormat.U2,
                "s",
                GemVariableKind.Ecid,
                SecsItem.U2(commDelaySeconds),
                SecsItem.U2(1),
                SecsItem.U2(3600)),
            val =>
            {
                if (sm != null && GemVariableHandlers.TryReadUint(val, out uint sec))
                {
                    sm.CommDelay = TimeSpan.FromSeconds(sec);
                }
            });
        RegisterEcid(
            new GemVariableDefinition(
                TimeFormatEcid,
                "TimeFormat",
                SecsItemFormat.U1,
                string.Empty,
                GemVariableKind.Ecid,
                SecsItem.U1(clock.UseExtendedFormat ? (byte)1 : (byte)0),
                SecsItem.U1(0),
                SecsItem.U1(1)),
            val =>
            {
                if (GemVariableHandlers.TryReadUint(val, out uint fmt))
                {
                    clock.UseExtendedFormat = fmt != 0;
                }
            });
        RegisterEcid(
            new GemVariableDefinition(
                MaxSpoolTransmitEcid,
                "MaxSpoolTransmit",
                SecsItemFormat.U4,
                string.Empty,
                GemVariableKind.Ecid,
                SecsItem.U4((uint)Math.Max(0, options.MaxSpoolTransmit)),
                SecsItem.U4(0),
                SecsItem.U4(int.MaxValue)));
        RegisterEcid(
            new GemVariableDefinition(
                OverwriteSpoolEcid,
                "OverwriteSpool",
                SecsItemFormat.Boolean,
                string.Empty,
                GemVariableKind.Ecid,
                SecsItem.Bool(options.SpoolFullPolicy == GemSpoolFullPolicy.Overwrite)));
        RegisterEcid(
            new GemVariableDefinition(
                DeviceIdEcid,
                "DeviceId",
                SecsItemFormat.U2,
                string.Empty,
                GemVariableKind.Ecid,
                SecsItem.U2(options.DeviceId),
                SecsItem.U2(0),
                SecsItem.U2(32767)));
    }
}
