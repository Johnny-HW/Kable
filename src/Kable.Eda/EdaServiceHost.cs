namespace Kable.Eda;

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Eda.E125;
using Kable.Eda.E132;
using Kable.Eda.E134;
using Kable.Gem;
using Kable.Gem.Modeling;

/// <summary>
/// Unified SEMI Interface A / EDA service host composing E125 self-description, E132 session ACL, and E134 data collection.
/// </summary>
[SuppressMessage(
    "IDisposableAnalyzers.Correctness",
    "IDISP006:Implement IDisposable",
    Justification = "EdaServiceHost implements IAsyncDisposable and disposes owned dependencies asynchronously.")]
public sealed class EdaServiceHost : IAsyncDisposable
{
    private readonly IGemEngine? _gemEngine;
    private readonly EdaGemBridge? _ownedBridge;
    private readonly E134DataCollectionManager? _ownedDataCollection;
    private E125EquipmentModel _equipmentModel;
    private int _disposed;

    public EdaServiceHost(EdaOptions? options = null, IGemEngine? gemEngine = null)
    {
        Options = options ?? new EdaOptions();
        Options.NormalizeAndValidate();
        _gemEngine = gemEngine;

        Sessions = new E132SessionManager(Options.E132);
        _ownedDataCollection = new E134DataCollectionManager(Sessions, options: Options.E134);
        DataCollection = _ownedDataCollection;

        if (gemEngine is not null)
        {
            _ownedBridge = new EdaGemBridge(gemEngine, DataCollection);
            GemBridge = _ownedBridge;
        }

        _equipmentModel = BuildInitialModel(gemEngine, Options.EquipmentId);
    }

    internal EdaServiceHost(
        EdaOptions options,
        IGemEngine? gemEngine,
        E132SessionManager sessions,
        E134DataCollectionManager dataCollection,
        EdaGemBridge? gemBridge)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        Options.NormalizeAndValidate();
        _gemEngine = gemEngine;
        Sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        DataCollection = dataCollection ?? throw new ArgumentNullException(nameof(dataCollection));
        GemBridge = gemBridge;
        _equipmentModel = BuildInitialModel(gemEngine, Options.EquipmentId);
    }

    public EdaOptions Options { get; }
    public E132SessionManager Sessions { get; }
    public E134DataCollectionManager DataCollection { get; }
    public EdaGemBridge? GemBridge { get; }
    public E125EquipmentModel EquipmentModel => Volatile.Read(ref _equipmentModel);

    public E125EquipmentModel RefreshEquipmentModel(GemModelDocument? supplementaryDocument = null)
    {
        ThrowIfDisposed();
        E125EquipmentModel projected = _gemEngine is not null
            ? E125GemModelProjector.Project(_gemEngine, supplementaryDocument, Options.EquipmentId)
            : supplementaryDocument is not null
                ? E125GemModelProjector.Project(supplementaryDocument, Options.EquipmentId)
                : BuildInitialModel(null, Options.EquipmentId);
        Volatile.Write(ref _equipmentModel, projected);
        return projected;
    }

    public E125EquipmentModel GetEquipmentModel(string sessionId)
    {
        ThrowIfDisposed();
        RequireReadOnlySession(sessionId);
        return EquipmentModel;
    }

    public string GetEquipmentModelXml(string sessionId)
        => E125ModelSerializer.ToXml(GetEquipmentModel(sessionId));

    public string GetEquipmentModelJson(string sessionId)
        => E125ModelSerializer.ToJson(GetEquipmentModel(sessionId));

    public E132SessionResult EstablishSession(E132EstablishRequest request)
    {
        ThrowIfDisposed();
        return Sessions.EstablishSession(request);
    }

    public E132SessionResult RenewLease(string sessionId, TimeSpan? requestedLeaseDuration = null)
    {
        ThrowIfDisposed();
        return Sessions.RenewLease(sessionId, requestedLeaseDuration);
    }

    public bool TerminateSession(string sessionId)
    {
        ThrowIfDisposed();
        return Sessions.TerminateSession(sessionId);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _ownedBridge?.Dispose();

        if (_ownedDataCollection is not null)
        {
            await _ownedDataCollection.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void RequireReadOnlySession(string sessionId)
    {
        if (!Sessions.TryAuthorize(sessionId, E132Role.ReadOnly, out _, out E132RejectReason reason))
        {
            throw new E134UnauthorizedException(reason, $"E125 model access denied: {reason}.");
        }
    }

    private static E125EquipmentModel BuildInitialModel(IGemEngine? engine, string equipmentId)
    {
        if (engine is not null)
        {
            return E125GemModelProjector.Project(engine, equipmentId: equipmentId);
        }

        var root = new E125ModuleNode(
            equipmentId,
            equipmentId,
            "Equipment",
            [],
            [],
            [],
            [],
            new Dictionary<string, string>(StringComparer.Ordinal));
        return new E125EquipmentModel(equipmentId, "Kable.Eda", "1.0.0", root);
    }

    private void ThrowIfDisposed()
        => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
}
