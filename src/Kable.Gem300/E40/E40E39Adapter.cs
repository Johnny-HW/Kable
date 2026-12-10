namespace Kable.Gem300.E40;

using System;
using Kable.Gem300.E39;
using Kable.Hsms.Secs2;

/// <summary>
/// Projects SEMI E40 Process Job instances into the SEMI E39 Object Services store with live attributes.
/// </summary>
internal sealed class E40E39Adapter
{
    public const string ProcessJobObjectType = "ProcessJob";

    private readonly IE39ObjectStore _store;

    public E40E39Adapter(IE39ObjectStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        RegisterObjectType();
    }

    public void RegisterJob(E40ProcessJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var record = new E39ObjectRecord(ProcessJobObjectType, job.ProcessJobId, job.CreatedAtUtc);
        record.SetDynamicAttribute("ObjID", () => SecsItem.A(job.ProcessJobId));
        record.SetDynamicAttribute("ObjType", () => SecsItem.A(ProcessJobObjectType));
        record.SetDynamicAttribute("PRState", () => SecsItem.U1((byte)job.State));
        record.SetDynamicAttribute("PRProcessStart", () => SecsItem.Bool(job.ProcessStart));
        record.SetDynamicAttribute("PRMtlType", () => SecsItem.B((byte)job.MaterialFormat));
        record.SetDynamicAttribute("PRMtlNameList", () => E40SecsCodec.EncodeMaterialList(job.Materials));
        record.SetDynamicAttribute("RecID", () => SecsItem.A(job.Recipe.RecipeId));
        record.SetDynamicAttribute("PauseEvent", () => EncodeStrings(job.PauseEvents));
        _store.Upsert(record);
    }

    public void UnregisterJob(string processJobId)
        => _store.Remove(ProcessJobObjectType, processJobId);

    private void RegisterObjectType()
    {
        _store.RegisterObjectType(new E39ObjectTypeDefinition(
            ProcessJobObjectType,
            [
                new("ObjID"),
                new("ObjType"),
                new("PRState"),
                new("PRProcessStart"),
                new("PRMtlType"),
                new("PRMtlNameList"),
                new("RecID"),
                new("PauseEvent")
            ],
            CanHostCreate: false,
            CanHostDelete: false));
    }

    private static SecsItem EncodeStrings(System.Collections.Generic.IReadOnlyList<string> values)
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
}
