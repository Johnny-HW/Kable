namespace Kable.Gem300.E94;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem300.Abstractions;
using Kable.Gem300.E39;
using Kable.Hsms.Secs2;

/// <summary>
/// Registers the SEMI E39 "ControlJob" object type, live attributes, and S14F9/S14F11/S14F13 hooks.
/// </summary>
internal sealed class E94E39Adapter
{
    public const string ControlJobObjectType = "ControlJob";

    private readonly IE39ObjectStore _store;

    public E94E39Adapter(
        IE39ObjectStore store,
        E39ObjectServiceManager? objectServices,
        Func<string, IReadOnlyDictionary<string, SecsItem>, E94ControlJob?> createFromE39,
        Func<string, Gem300Error?> deleteFromE39,
        Func<string, string, IReadOnlyDictionary<string, SecsItem>, CancellationToken, Task<E39ActionResult>> handleActionAsync)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        RegisterObjectType(createFromE39, deleteFromE39);
        objectServices?.RegisterActionHandler(ControlJobObjectType, "*", (req, ct) =>
            handleActionAsync(req.ObjectId, req.Command, req.Parameters, ct));
    }

    public void RegisterJob(E94ControlJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        _store.Upsert(CreateRecord(job));
    }

    public void UnregisterJob(string controlJobId)
        => _store.Remove(ControlJobObjectType, controlJobId);

    public E39ObjectRecord CreateRecord(E94ControlJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var record = new E39ObjectRecord(ControlJobObjectType, job.ControlJobId, job.CreatedAtUtc);
        record.SetDynamicAttribute("ObjID", () => SecsItem.A(job.ControlJobId));
        record.SetDynamicAttribute("ObjType", () => SecsItem.A(ControlJobObjectType));
        record.SetDynamicAttribute("State", () => SecsItem.U1((byte)job.State));
        record.SetDynamicAttribute("CurrentPRJob", () => SecsItem.A(job.CurrentProcessJobId));
        record.SetDynamicAttribute("CarrierInputSpec", () => EncodeStringList(job.CarrierInputSpec));
        record.SetDynamicAttribute("MtlOutSpec", () => EncodeStringList(job.MaterialOutSpec));
        record.SetDynamicAttribute("ProcessingCtrlSpec", () => EncodeProcessingCtrlSpec(job.ProcessJobIds));
        record.SetDynamicAttribute("StartMethod", () => SecsItem.Bool(job.StartMethod == E94StartMethod.AutoStart));
        record.SetDynamicAttribute("DataCollectionPlan", () => SecsItem.A(job.DataCollectionPlan));
        record.SetDynamicAttribute("PauseEvent", () => EncodeStringList(job.PauseEvents));
        return record;
    }

    public static E94ControlJobCreateRequest ParseCreateRequest(
        string objectId,
        IReadOnlyDictionary<string, SecsItem> attrs)
    {
        List<string> carriers = TryGetAttribute(attrs, "CarrierInputSpec", out SecsItem? carrierItem)
            ? ParseStringList(carrierItem)
            : [];
        List<string> mtlOut = TryGetAttribute(attrs, "MtlOutSpec", out SecsItem? outItem)
            ? ParseStringList(outItem)
            : [];
        List<string> prJobs = ParseProcessJobIds(attrs);
        E94StartMethod startMethod = TryGetAttribute(attrs, "StartMethod", out SecsItem? startItem)
            ? ParseStartMethod(startItem)
            : E94StartMethod.HostStart;
        string dcp = TryGetAttribute(attrs, "DataCollectionPlan", out SecsItem? dcpItem) &&
                     dcpItem.Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8
            ? dcpItem.GetString()
            : string.Empty;
        List<string> pauseEvents = TryGetAttribute(attrs, "PauseEvent", out SecsItem? pauseItem)
            ? ParseStringList(pauseItem)
            : [];

        return new E94ControlJobCreateRequest(
            objectId,
            carriers,
            prJobs,
            startMethod,
            dcp,
            mtlOut,
            pauseEvents);
    }

    private void RegisterObjectType(
        Func<string, IReadOnlyDictionary<string, SecsItem>, E94ControlJob?> createFromE39,
        Func<string, Gem300Error?> deleteFromE39)
    {
        _store.RegisterObjectType(new E39ObjectTypeDefinition(
            ControlJobObjectType,
            [
                new("ObjID"),
                new("ObjType"),
                new("State"),
                new("CurrentPRJob"),
                new("CarrierInputSpec"),
                new("MtlOutSpec"),
                new("ProcessingCtrlSpec"),
                new("StartMethod"),
                new("DataCollectionPlan"),
                new("PauseEvent")
            ],
            CanHostCreate: true,
            CanHostDelete: true,
            Factory: (objectId, attrs) =>
            {
                E94ControlJob? created = createFromE39(objectId, attrs);
                return created is not null
                    ? CreateRecord(created)
                    : new E39ObjectRecord(ControlJobObjectType, objectId);
            },
            DeleteValidator: (record, _) => deleteFromE39(record.ObjectId)));
    }

    private static bool TryGetAttribute(
        IReadOnlyDictionary<string, SecsItem> attrs,
        string name,
        out SecsItem value)
    {
        if (attrs.TryGetValue(name, out SecsItem? direct))
        {
            value = direct;
            return true;
        }

        foreach (KeyValuePair<string, SecsItem> kvp in attrs)
        {
            if (string.Equals(kvp.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = kvp.Value;
                return true;
            }
        }

        value = null!;
        return false;
    }

    private static List<string> ParseProcessJobIds(IReadOnlyDictionary<string, SecsItem> attrs)
    {
        if (!TryGetAttribute(attrs, "ProcessingCtrlSpec", out SecsItem? item) &&
            !TryGetAttribute(attrs, "ProcessJobList", out item) &&
            !TryGetAttribute(attrs, "PRJobIDs", out item))
        {
            return [];
        }

        if (item.Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8)
        {
            string single = item.GetString();
            return string.IsNullOrWhiteSpace(single) ? [] : [single];
        }

        if (item.Format != SecsItemFormat.List)
        {
            return [];
        }

        var result = new List<string>(item.Count);
        for (int i = 0; i < item.Count; i++)
        {
            SecsItem entry = item[i];
            if (entry.Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8)
            {
                string id = entry.GetString();
                if (!string.IsNullOrWhiteSpace(id))
                {
                    result.Add(id);
                }
            }
            else if (entry.Format == SecsItemFormat.List &&
                     entry.Count > 0 &&
                     entry[0].Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8)
            {
                string id = entry[0].GetString();
                if (!string.IsNullOrWhiteSpace(id))
                {
                    result.Add(id);
                }
            }
        }

        return result;
    }

    private static List<string> ParseStringList(SecsItem item)
    {
        if (item.Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8)
        {
            string text = item.GetString();
            return string.IsNullOrWhiteSpace(text) ? [] : [text];
        }

        if (item.Format != SecsItemFormat.List)
        {
            return [];
        }

        var list = new List<string>(item.Count);
        for (int i = 0; i < item.Count; i++)
        {
            if (item[i].Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8)
            {
                string value = item[i].GetString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    list.Add(value);
                }
            }
        }

        return list;
    }

    private static E94StartMethod ParseStartMethod(SecsItem item)
    {
        if (item.Format == SecsItemFormat.Boolean && item.Count == 1)
        {
            return item.GetBoolean() ? E94StartMethod.AutoStart : E94StartMethod.HostStart;
        }

        if (SecsItemReader.TryReadUInt32(item, out uint numeric))
        {
            return numeric != 0 ? E94StartMethod.AutoStart : E94StartMethod.HostStart;
        }

        if (item.Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8)
        {
            string text = item.GetString().Trim();
            if (string.Equals(text, "AUTO", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "AUTOSTART", StringComparison.OrdinalIgnoreCase))
            {
                return E94StartMethod.AutoStart;
            }
        }

        return E94StartMethod.HostStart;
    }

    private static SecsItem EncodeStringList(IReadOnlyList<string> values)
    {
        if (values.Count == 0)
        {
            return SecsItem.L();
        }

        var items = new SecsItem[values.Count];
        for (int i = 0; i < values.Count; i++)
        {
            items[i] = SecsItem.A(values[i]);
        }

        return SecsItem.L(items);
    }

    private static SecsItem EncodeProcessingCtrlSpec(IReadOnlyList<string> processJobIds)
    {
        if (processJobIds.Count == 0)
        {
            return SecsItem.L();
        }

        var items = new SecsItem[processJobIds.Count];
        for (int i = 0; i < processJobIds.Count; i++)
        {
            items[i] = SecsItem.L(SecsItem.A(processJobIds[i]), SecsItem.L(), SecsItem.L());
        }

        return SecsItem.L(items);
    }
}
