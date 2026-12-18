namespace Kable.Hsms;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Kable.Core;
using Kable.Exceptions;
using Kable.Hsms.Protocol;

/// <summary>
/// Tracks active HSMS server sessions and enforces optional <see cref="HsmsOptions.SingleSelectedSession"/> gating.
/// </summary>
internal sealed class HsmsServerSessionCoordinator
{
    private readonly ConcurrentDictionary<string, HsmsServerSessionState> _sessions = new(StringComparer.Ordinal);
    private readonly object _selectionSync = new();
    private HsmsServerSessionState? _selectedSession;

    public bool HasSelectedSession
    {
        get
        {
            lock (_selectionSync)
            {
                if (_selectedSession is { IsSelected: true } active && active.Session.IsConnected)
                {
                    return true;
                }
            }

            foreach (var kvp in _sessions)
            {
                if (kvp.Value.IsSelected && kvp.Value.Session.IsConnected)
                {
                    return true;
                }
            }

            return false;
        }
    }

    public void Add(HsmsServerSessionState state) => _sessions[state.Session.ConnectionId] = state;

    public bool TryGet(string connectionId, out HsmsServerSessionState? state)
        => _sessions.TryGetValue(connectionId, out state);

    public ICollection<string> GetConnectionIds() => _sessions.Keys;

    public bool TrySelect(HsmsServerSessionState state, bool singleSelectedSession)
    {
        lock (_selectionSync)
        {
            if (singleSelectedSession
                && _selectedSession is { IsSelected: true } active
                && !ReferenceEquals(active, state)
                && active.Session.IsConnected)
            {
                return false;
            }

            bool selectedNow = state.TryMarkSelected();
            if (selectedNow && singleSelectedSession)
            {
                _selectedSession = state;
            }

            return selectedNow;
        }
    }

    public bool Deselect(HsmsServerSessionState state, bool restartT7)
    {
        lock (_selectionSync)
        {
            if (ReferenceEquals(_selectedSession, state))
            {
                _selectedSession = null;
            }
        }

        return state.MarkDeselected(restartT7);
    }

    public IServerSession<HsmsMessage>? RemoveAndDeselect(string connectionId, out bool wasSelected)
    {
        if (!_sessions.TryRemove(connectionId, out var state))
        {
            wasSelected = false;
            return null;
        }

        IServerSession<HsmsMessage> session = state.Session;
        wasSelected = Deselect(state, restartT7: false);
        state.Dispose();
        return session;
    }

    public void RestartLinktestTimers()
    {
        foreach (var kvp in _sessions)
        {
            if (kvp.Value.IsSelected && kvp.Value.Session.IsConnected)
            {
                kvp.Value.RestartLinktestTimer();
            }
        }
    }

    public HsmsServerSessionState RequireSelected()
    {
        lock (_selectionSync)
        {
            if (_selectedSession is { IsSelected: true } active && active.Session.IsConnected)
            {
                return active;
            }
        }

        foreach (var kvp in _sessions)
        {
            var state = kvp.Value;
            if (state.IsSelected && state.Session.IsConnected)
            {
                return state;
            }
        }

        throw new DeviceDisconnectedException("No selected HSMS server session is available.");
    }

    public HsmsServerSessionState RequireSelected(IServerSession<HsmsMessage> session)
    {
        if (!_sessions.TryGetValue(session.ConnectionId, out var state)
            || !ReferenceEquals(state.Session, session)
            || !state.Session.IsConnected)
        {
            throw new DeviceDisconnectedException($"HSMS server session {session.ConnectionId} is not connected.");
        }

        if (!state.IsSelected)
        {
            throw new HsmsException($"HSMS server session {session.ConnectionId} is not selected.");
        }

        return state;
    }
}
