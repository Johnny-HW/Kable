namespace Kable.Gem300.E87;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem300.Abstractions;
using Kable.Hsms.Secs2;

/// <summary>
/// Executes SEMI E87 S3F17 CarrierAction and S3F25 PortAction commands against <see cref="E87CarrierOperations"/>.
/// </summary>
internal sealed class E87CommandExecutor
{
    private readonly E87CarrierOperations _carrierOps;
    private readonly E87PortOperations _portOps;

    public E87CommandExecutor(E87CarrierOperations carrierOps, E87PortOperations portOps)
    {
        _carrierOps = carrierOps ?? throw new ArgumentNullException(nameof(carrierOps));
        _portOps = portOps ?? throw new ArgumentNullException(nameof(portOps));
    }

    public async Task<E87ActionResult> ExecuteCarrierActionAsync(
        E87CarrierActionRequest request,
        Func<string, IReadOnlyList<E87SlotState>, CancellationToken, Task<bool>> onSlotMapRead,
        CancellationToken ct)
    {
        if (string.Equals(request.Action, "ProceedWithCarrier", StringComparison.OrdinalIgnoreCase))
        {
            return await _carrierOps.ProceedWithCarrierAsync(request.CarrierId, request.PortId, request.Parameters, onSlotMapRead, ct).ConfigureAwait(false);
        }

        if (string.Equals(request.Action, "CancelCarrier", StringComparison.OrdinalIgnoreCase))
        {
            return await _carrierOps.CancelCarrierAsync(request.CarrierId, request.PortId, ct).ConfigureAwait(false);
        }

        if (string.Equals(request.Action, "CancelCarrierAtPort", StringComparison.OrdinalIgnoreCase))
        {
            return await _carrierOps.CancelCarrierAtPortAsync(request.PortId, ct).ConfigureAwait(false);
        }

        if (string.Equals(request.Action, "CarrierRelease", StringComparison.OrdinalIgnoreCase))
        {
            return await _carrierOps.CarrierReleaseAsync(request.CarrierId, request.PortId, ct).ConfigureAwait(false);
        }

        if (string.Equals(request.Action, "Bind", StringComparison.OrdinalIgnoreCase))
        {
            return _carrierOps.BindCarrier(request.CarrierId, request.PortId, request.Parameters);
        }

        if (string.Equals(request.Action, "CancelBind", StringComparison.OrdinalIgnoreCase))
        {
            return _carrierOps.CancelBind(request.CarrierId, request.PortId);
        }

        if (string.Equals(request.Action, "ChangeAccess", StringComparison.OrdinalIgnoreCase))
        {
            return ChangeAccess(request.PortId, request.Parameters);
        }

        if (string.Equals(request.Action, "ReserveAtPort", StringComparison.OrdinalIgnoreCase))
        {
            return _portOps.ReserveAtPort(request.PortId);
        }

        if (string.Equals(request.Action, "CancelReservationAtPort", StringComparison.OrdinalIgnoreCase))
        {
            return _portOps.CancelReservationAtPort(request.PortId);
        }

        return E87ActionResult.Fail(
            E87Caack.InvalidCommand,
            Gem300ErrorCodes.CannotPerformNow,
            $"Unsupported S3F17 CarrierAction '{request.Action}'.");
    }

    public async Task<E87ActionResult> ExecutePortActionAsync(E87PortActionRequest request, CancellationToken ct)
    {
        if (string.Equals(request.Action, "ReserveAtPort", StringComparison.OrdinalIgnoreCase))
        {
            return _portOps.ReserveAtPort(request.PortId);
        }

        if (string.Equals(request.Action, "CancelReservationAtPort", StringComparison.OrdinalIgnoreCase))
        {
            return _portOps.CancelReservationAtPort(request.PortId);
        }

        if (string.Equals(request.Action, "ChangeAccess", StringComparison.OrdinalIgnoreCase))
        {
            return ChangeAccess(request.PortId, request.Parameters);
        }

        if (string.Equals(request.Action, "CancelCarrierAtPort", StringComparison.OrdinalIgnoreCase))
        {
            return await _carrierOps.CancelCarrierAtPortAsync(request.PortId, ct).ConfigureAwait(false);
        }

        if (string.Equals(request.Action, "InService", StringComparison.OrdinalIgnoreCase))
        {
            return await _portOps.SetPortServiceAsync(request.PortId, inService: true, ct).ConfigureAwait(false);
        }

        if (string.Equals(request.Action, "OutOfService", StringComparison.OrdinalIgnoreCase))
        {
            return await _portOps.SetPortServiceAsync(request.PortId, inService: false, ct).ConfigureAwait(false);
        }

        if (string.Equals(request.Action, "ChangeServiceStatus", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryParseServiceStatus(request.Parameters, out bool inService))
            {
                return E87ActionResult.Fail(
                    E87Caack.InvalidDataOrArgument,
                    Gem300ErrorCodes.InvalidParameterValue,
                    "ChangeServiceStatus requires SERVICESTATUS/INSERVICE parameter.");
            }

            return await _portOps.SetPortServiceAsync(request.PortId, inService, ct).ConfigureAwait(false);
        }

        return E87ActionResult.Fail(
            E87Caack.InvalidCommand,
            Gem300ErrorCodes.CannotPerformNow,
            $"Unsupported S3F25 PortAction '{request.Action}'.");
    }

    public E87ChangeAccessResult ExecuteChangeAccess(E87ChangeAccessRequest request)
    {
        if (!request.IsValidAccessMode || !request.AccessMode.HasValue)
        {
            return new E87ChangeAccessResult(
                E87Caack.InvalidDataOrArgument,
                [new E87PortError(0, Gem300ErrorCodes.InvalidParameterValue, "ChangeAccess requires valid ACCESSMODE (0=Manual, 1=Auto).")]);
        }

        IReadOnlyList<byte> targetPorts = request.PortIds.Count > 0
            ? request.PortIds
            : _portOps.GetRegisteredPortIds();

        if (targetPorts.Count == 0)
        {
            return new E87ChangeAccessResult(
                E87Caack.CannotPerformNow,
                [new E87PortError(0, Gem300ErrorCodes.ResourceNotAvailable, "No LoadPorts registered.")]);
        }

        var errors = new List<E87PortError>();
        int successCount = 0;
        E87Caack? firstFailureCaack = null;
        bool mixedFailures = false;

        for (int i = 0; i < targetPorts.Count; i++)
        {
            byte portId = targetPorts[i];
            E87ActionResult res = _portOps.ChangeAccess(portId, request.AccessMode.Value);
            if (res.Succeeded)
            {
                successCount++;
                continue;
            }

            if (firstFailureCaack is null)
            {
                firstFailureCaack = res.Caack;
            }
            else if (firstFailureCaack.Value != res.Caack)
            {
                mixedFailures = true;
            }

            for (int j = 0; j < res.Errors.Count; j++)
            {
                errors.Add(new E87PortError(portId, res.Errors[j].Code, res.Errors[j].Text));
            }
        }

        if (errors.Count == 0)
        {
            return new E87ChangeAccessResult(E87Caack.Ok, []);
        }

        E87Caack finalCaack = successCount > 0 || mixedFailures
            ? E87Caack.PerformedWithErrors
            : firstFailureCaack!.Value;

        return new E87ChangeAccessResult(finalCaack, errors);
    }

    private E87ActionResult ChangeAccess(byte portId, IReadOnlyDictionary<string, SecsItem> parameters)
    {
        if (!parameters.TryGetValue("ACCESSMODE", out SecsItem? modeItem) ||
            !E87SecsCodec.TryParseAccessMode(modeItem, out E87AccessMode mode))
        {
            return E87ActionResult.Fail(
                E87Caack.InvalidDataOrArgument,
                Gem300ErrorCodes.InvalidParameterValue,
                "ChangeAccess requires valid ACCESSMODE (0=Manual, 1=Auto).");
        }

        return _portOps.ChangeAccess(portId, mode);
    }

    private static bool TryParseServiceStatus(IReadOnlyDictionary<string, SecsItem> parameters, out bool inService)
    {
        inService = false;
        SecsItem? item = parameters.TryGetValue("SERVICESTATUS", out SecsItem? statusItem)
            ? statusItem
            : (parameters.TryGetValue("INSERVICE", out SecsItem? flagItem) ? flagItem : null);

        if (item is null)
        {
            return false;
        }

        if (SecsItemReader.TryReadUInt32(item, out uint numeric))
        {
            inService = numeric != 0;
            return true;
        }

        if (item.Format == SecsItemFormat.Boolean && item.Count == 1)
        {
            inService = item.GetBoolean();
            return true;
        }

        if (item.Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8)
        {
            string text = item.GetString();
            if (string.Equals(text, "INSERVICE", StringComparison.OrdinalIgnoreCase))
            {
                inService = true;
                return true;
            }

            if (string.Equals(text, "OUTOFSERVICE", StringComparison.OrdinalIgnoreCase))
            {
                inService = false;
                return true;
            }
        }

        return false;
    }
}
