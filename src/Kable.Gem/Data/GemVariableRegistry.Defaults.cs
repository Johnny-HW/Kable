namespace Kable.Gem.Data;

using System;
using System.Globalization;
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

        Roles.Bind(GemSemanticRoles.Clock, ClockSvid);
        Roles.Bind(GemSemanticRoles.ControlState, ControlStateSvid);
        Roles.Bind(GemSemanticRoles.PreviousControlState, PreviousControlStateSvid);
        Roles.Bind(GemSemanticRoles.ProcessState, ProcessStateSvid);
        Roles.Bind(GemSemanticRoles.PreviousProcessState, PreviousProcessStateSvid);
        Roles.Bind(GemSemanticRoles.CommState, CommStateSvid);
        Roles.Bind(GemSemanticRoles.SpoolState, SpoolStateSvid);
        Roles.Bind(GemSemanticRoles.EventsEnabled, EventsEnabledSvid);
        Roles.Bind(GemSemanticRoles.AlarmsEnabled, AlarmsEnabledSvid);
        Roles.Bind(GemSemanticRoles.AlarmsSet, AlarmsSetSvid);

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

        Roles.Bind(GemSemanticRoles.EstablishCommTimeout, EstablishCommTimeoutEcid);
        Roles.Bind(GemSemanticRoles.TimeFormat, TimeFormatEcid);
        Roles.Bind(GemSemanticRoles.MaxSpoolTransmit, MaxSpoolTransmitEcid);
        Roles.Bind(GemSemanticRoles.OverwriteSpool, OverwriteSpoolEcid);
        Roles.Bind(GemSemanticRoles.DeviceId, DeviceIdEcid);
    }

    private static bool IsValueWithinBounds(GemVariableDefinition def, SecsItem value)
    {
        if (value.Format != def.Format)
        {
            return false;
        }

        if (def.MinValue is null && def.MaxValue is null)
        {
            return true;
        }

        if (!TryToComparableDouble(value, out double actual))
        {
            return false;
        }

        if (def.MinValue != null && TryToComparableDouble(def.MinValue, out double min) && actual < min)
        {
            return false;
        }

        if (def.MaxValue != null && TryToComparableDouble(def.MaxValue, out double max) && actual > max)
        {
            return false;
        }

        return true;
    }

    private static bool TryToComparableDouble(SecsItem item, out double result)
    {
        if (item.Count == 0)
        {
            result = 0;
            return false;
        }

        switch (item.Format)
        {
            case SecsItemFormat.I1: result = item.GetI1(); return true;
            case SecsItemFormat.I2: result = item.GetI2(); return true;
            case SecsItemFormat.I4: result = item.GetI4(); return true;
            case SecsItemFormat.I8: result = item.GetI8(); return true;
            case SecsItemFormat.U1: result = item.GetU1(); return true;
            case SecsItemFormat.U2: result = item.GetU2(); return true;
            case SecsItemFormat.U4: result = item.GetU4(); return true;
            case SecsItemFormat.U8: result = item.GetU8(); return true;
            case SecsItemFormat.F4: result = item.GetF4(); return true;
            case SecsItemFormat.F8: result = item.GetF8(); return true;
            default:
                result = Convert.ToDouble(0, CultureInfo.InvariantCulture);
                return false;
        }
    }
}
