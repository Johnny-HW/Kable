namespace Kable.Gem300.E39;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Routing;
using Kable.Gem300.Abstractions;
using Kable.Hsms.Secs2;

/// <summary>
/// SEMI E39 Object Services Standard (OSS) manager handling Stream 14 (S14F1..S14F16) and pluggable object types/actions.
/// </summary>
public sealed partial class E39ObjectServiceManager
{
    private readonly IE39ObjectStore _store;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<(string ObjectType, string Command), Func<E39ActionRequest, CancellationToken, Task<E39ActionResult>>> _actionHandlers = new();

    public E39ObjectServiceManager(IE39ObjectStore? store = null, TimeProvider? timeProvider = null)
    {
        _store = store ?? new InMemoryE39ObjectStore();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public IE39ObjectStore Store => _store;

    public void RegisterHandlers(GemStreamRouter router)
    {
        ArgumentNullException.ThrowIfNull(router);
        RegisterGeneratedHandlers(router);
    }

    public void RegisterObjectType(E39ObjectTypeDefinition definition)
        => _store.RegisterObjectType(definition);

    public void RegisterObjectType(
        string objectType,
        IReadOnlyList<E39AttributeDefinition> attributes,
        Func<string, IReadOnlyDictionary<string, SecsItem>, E39ObjectRecord>? factory = null,
        bool canHostCreate = false,
        bool canHostDelete = false)
        => _store.RegisterObjectType(new E39ObjectTypeDefinition(objectType, attributes, canHostCreate, canHostDelete, factory));

    public void RegisterActionHandler(
        string objectType,
        string command,
        Func<E39ActionRequest, CancellationToken, Task<E39ActionResult>> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(objectType);
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ArgumentNullException.ThrowIfNull(handler);
        _actionHandlers[(objectType, command)] = handler;
    }

    public void RegisterActionHandler(
        string objectType,
        string command,
        Func<E39ActionRequest, E39ActionResult> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        RegisterActionHandler(objectType, command, (req, _) => Task.FromResult(handler(req)));
    }

    [GemHandler(14, 1)]
    private SecsItem HandleS14F1(SecsItem? body)
    {
        E39GetAttrRequest req = E39SecsCodec.DecodeS14F1(body);
        var errors = new List<Gem300Error>();

        if (!string.IsNullOrEmpty(req.ObjectType) && !_store.TryGetObjectType(req.ObjectType, out _))
        {
            errors.Add(new Gem300Error(Gem300ErrorCodes.UnknownObjectType, $"Unknown object type '{req.ObjectType}'."));
            return E39SecsCodec.EncodeObjectAttributeListReply([], errors);
        }

        IReadOnlyList<E39ObjectRecord> matched = E39TargetResolver.ResolveQueryTargets(
            _store, req.ObjectSpecifier, req.ObjectType, req.ObjectIds, req.Filters, errors);

        var results = new List<(string, IReadOnlyList<KeyValuePair<string, SecsItem>>)>(matched.Count);
        for (int i = 0; i < matched.Count; i++)
        {
            results.Add((matched[i].ObjectId, matched[i].GetAttributesSnapshot(req.AttributeNames, errors)));
        }

        return E39SecsCodec.EncodeObjectAttributeListReply(results, errors);
    }

    [GemHandler(14, 3)]
    private SecsItem HandleS14F3(SecsItem? body)
    {
        E39SetAttrRequest req = E39SecsCodec.DecodeS14F3(body);
        var errors = new List<Gem300Error>();

        if (!string.IsNullOrEmpty(req.ObjectType) && !_store.TryGetObjectType(req.ObjectType, out _))
        {
            errors.Add(new Gem300Error(Gem300ErrorCodes.UnknownObjectType, $"Unknown object type '{req.ObjectType}'."));
            return E39SecsCodec.EncodeObjectAttributeListReply([], errors);
        }

        IReadOnlyList<E39ObjectRecord> matched = E39TargetResolver.ResolveQueryTargets(
            _store, req.ObjectSpecifier, req.ObjectType, req.ObjectIds, null, errors);

        var results = new List<(string, IReadOnlyList<KeyValuePair<string, SecsItem>>)>(matched.Count);
        for (int i = 0; i < matched.Count; i++)
        {
            var updated = new List<KeyValuePair<string, SecsItem>>(req.Updates.Count);
            for (int j = 0; j < req.Updates.Count; j++)
            {
                KeyValuePair<string, SecsItem> kvp = req.Updates[j];
                if (matched[i].TrySetAttribute(kvp.Key, kvp.Value, out Gem300Error? err))
                {
                    updated.Add(kvp);
                }
                else if (err is not null)
                {
                    errors.Add(err);
                }
            }

            results.Add((matched[i].ObjectId, updated));
        }

        return E39SecsCodec.EncodeObjectAttributeListReply(results, errors);
    }

    [GemHandler(14, 5)]
    private SecsItem HandleS14F5(SecsItem? body)
    {
        _ = E39SecsCodec.DecodeS14F5(body);
        return E39SecsCodec.EncodeS14F6(_store.GetObjectTypes(), []);
    }

    [GemHandler(14, 7)]
    private SecsItem HandleS14F7(SecsItem? body)
    {
        (_, IReadOnlyList<string> requestedTypes) = E39SecsCodec.DecodeS14F7(body);
        IReadOnlyList<string> targetTypes = requestedTypes.Count > 0 ? requestedTypes : _store.GetObjectTypes();
        var results = new List<(string, IReadOnlyList<string>)>(targetTypes.Count);
        var errors = new List<Gem300Error>();

        for (int i = 0; i < targetTypes.Count; i++)
        {
            string objType = targetTypes[i];
            if (_store.TryGetObjectType(objType, out E39ObjectTypeDefinition? def))
            {
                var names = new string[def.Attributes.Count];
                for (int j = 0; j < def.Attributes.Count; j++)
                {
                    names[j] = def.Attributes[j].Name;
                }

                results.Add((objType, names));
            }
            else
            {
                errors.Add(new Gem300Error(Gem300ErrorCodes.UnknownObjectType, $"Unknown object type '{objType}'."));
            }
        }

        return E39SecsCodec.EncodeS14F8(results, errors);
    }

    [GemHandler(14, 9)]
    private SecsItem HandleS14F9(SecsItem? body)
    {
        E39CreateObjectRequest req = E39SecsCodec.DecodeS14F9(body);
        if (!_store.TryGetObjectType(req.ObjectType, out E39ObjectTypeDefinition? def))
        {
            return E39SecsCodec.EncodeS14F10(
                req.ObjectSpecifier,
                [],
                [new Gem300Error(Gem300ErrorCodes.UnknownTargetObjectType, $"Unknown object type '{req.ObjectType}'.")]);
        }

        if (!def.CanHostCreate || def.Factory is null)
        {
            return E39SecsCodec.EncodeS14F10(
                req.ObjectSpecifier,
                [],
                [new Gem300Error(Gem300ErrorCodes.CannotPerformNow, $"Object type '{req.ObjectType}' does not allow host creation.")]);
        }

        string objectId = E39TargetResolver.ResolveCreateObjectId(req, _timeProvider);
        if (string.IsNullOrEmpty(objectId))
        {
            return E39SecsCodec.EncodeS14F10(
                req.ObjectSpecifier,
                [],
                [new Gem300Error(Gem300ErrorCodes.InsufficientParameters, "OBJID or non-empty OBJSPEC is required.")]);
        }

        E39ObjectRecord created = def.Factory(objectId, req.Attributes);
        if (!_store.TryAdd(created))
        {
            return E39SecsCodec.EncodeS14F10(
                created.ObjectSpecifier,
                [],
                [new Gem300Error(Gem300ErrorCodes.DuplicateObject, $"Object '{created.ObjectSpecifier}' already exists.")]);
        }

        return E39SecsCodec.EncodeS14F10(created.ObjectSpecifier, created.GetAttributesSnapshot(null), []);
    }

    [GemHandler(14, 11)]
    private SecsItem HandleS14F11(SecsItem? body)
    {
        E39DeleteObjectRequest req = E39SecsCodec.DecodeS14F11(body);
        var errors = new List<Gem300Error>();
        E39ObjectRecord? target = E39TargetResolver.ResolveSingleTarget(
            _store, req.ObjectSpecifier, req.ObjectType, req.ObjectIds, req.Attributes, errors);

        if (target is null)
        {
            return E39SecsCodec.EncodeActionOrDeleteReply([], errors);
        }

        if (!_store.TryGetObjectType(target.ObjectType, out E39ObjectTypeDefinition? def) || !def.CanHostDelete)
        {
            errors.Add(new Gem300Error(Gem300ErrorCodes.CannotPerformNow, $"Object '{target.ObjectSpecifier}' cannot be deleted by host."));
            return E39SecsCodec.EncodeActionOrDeleteReply([], errors);
        }

        Gem300Error? deleteError = def.DeleteValidator?.Invoke(target, req.Attributes);
        if (deleteError is not null)
        {
            errors.Add(deleteError);
            return E39SecsCodec.EncodeActionOrDeleteReply([], errors);
        }

        IReadOnlyList<KeyValuePair<string, SecsItem>> snapshot = target.GetAttributesSnapshot(null);
        _store.Remove(target.ObjectType, target.ObjectId);
        return E39SecsCodec.EncodeActionOrDeleteReply(snapshot, []);
    }

    [GemHandler(14, 13)]
    private Task<SecsItem> HandleS14F13Async(SecsItem? body, CancellationToken ct)
        => ExecuteWireActionAsync(E39SecsCodec.DecodeS14F13(body), ct);

    [GemHandler(14, 15)]
    private Task<SecsItem> HandleS14F15Async(SecsItem? body, CancellationToken ct)
        => ExecuteWireActionAsync(E39SecsCodec.DecodeS14F15(body), ct);

    private async Task<SecsItem> ExecuteWireActionAsync(E39WireActionRequest wireReq, CancellationToken ct)
    {
        var errors = new List<Gem300Error>();
        E39ObjectRecord? target = E39TargetResolver.ResolveSingleTarget(
            _store, wireReq.ObjectSpecifier, wireReq.ObjectType, wireReq.ObjectIds, wireReq.Parameters, errors);

        if (target is null)
        {
            return E39SecsCodec.EncodeActionOrDeleteReply([], errors);
        }

        if (!_actionHandlers.TryGetValue((target.ObjectType, wireReq.Command), out var handler) &&
            !_actionHandlers.TryGetValue((target.ObjectType, "*"), out handler))
        {
            return E39SecsCodec.EncodeActionOrDeleteReply(
                [],
                [new Gem300Error(Gem300ErrorCodes.CannotPerformNow, $"Unsupported action '{wireReq.Command}' for '{target.ObjectType}'.")]);
        }

        var actionRequest = new E39ActionRequest(
            target.ObjectType,
            target.ObjectId,
            target.ObjectSpecifier,
            wireReq.Command,
            wireReq.Parameters,
            wireReq.IsSupervised);

        E39ActionResult result = await handler(actionRequest, ct).ConfigureAwait(false);
        return E39SecsCodec.EncodeActionOrDeleteReply(result.Results, result.Errors);
    }
}
