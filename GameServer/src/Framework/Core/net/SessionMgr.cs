using DotNetty.Common.Utilities;
using DotNetty.Transport.Channels;
using System;
using System.Configuration;
using System.Net;
using System.Linq;
using System.Threading;
using System.Collections.Concurrent;
using System.Threading.Tasks;

namespace Framework.Core.Net
{
    public partial class SessionMgr {
        public static SessionMgr Instance = new SessionMgr();

        
        private AttributeKey<IdSession> SESSION_KEY = AttributeKey<IdSession>.ValueOf("session");
        private long autoId = 0;
        public object BindingSync { get; } = new object();
        private readonly ConcurrentDictionary<long, IdSession> accountSessions = new();
        private readonly ConcurrentDictionary<IdSession, byte> closeAfterResponseSessions = new();

        public bool IsPlayerOnline(long accountId, long playerId) =>
            playerId > 0 && accountSessions.TryGetValue(accountId, out var session) &&
            session.playerId == playerId && session.client?.Active == true;

        public IdSession[] OnlineSessions() => accountSessions.Values
            .Where(s => s.playerId > 0 && s.client?.Active == true).ToArray();

        // Counts authenticated accounts, including those still preparing a player.
        // Read and update under BindingSync, without scanning all sessions per login.
        private int boundAccounts;
        internal bool HasAdmissionSlot(long accountId, int limit)
        {
            lock (BindingSync)
                return limit == 0 || boundAccounts < limit || accountSessions.ContainsKey(accountId);
        }

        public int OnlinePlayerCount => accountSessions.Values
            .Where(s => s.playerId > 0 && s.client?.Active == true)
            .Select(s => s.playerId).Distinct().Count();

        public IdSession GatewaySession = null;

        public void Init() {
            this.autoId = 0;
            lock (BindingSync)
            {
                accountSessions.Clear();
                boundAccounts = 0;
            }
            StartIdleChecks();
        }

        public void SetSessionChannel(IdSession s, IChannel channel) {
            s.client = channel;
            IAttribute<IdSession> sessionAttr = channel.GetAttribute(SESSION_KEY);
            sessionAttr.CompareAndSet(null, s);
        }

        public void GatewayConnectToServer(IChannel channel) {
            if (this.GatewaySession == null) {
                this.GatewaySession = this.CreateIdSession(channel, false);
            }
            else {
                this.SetSessionChannel(this.GatewaySession, channel);
            }
        }

        public void GatewayDisconnectFromServer() {
            this.GatewaySession.client = null;
        }

        public IdSession CreateIdSession(IChannel channel, bool isWebSocket = false) {
            IdSession session = new IdSession();
            session.accountId = 0;
            session.authSessionId = null;
            session.playerId = 0;

            long id = Interlocked.Increment(ref autoId);
            session.distributeKey = id;

            session.client = channel;
            session.isWebSocket = isWebSocket;

            // channel --->������ session;
            if (channel != null) {
                IAttribute<IdSession> sessionAttr = channel.GetAttribute(SESSION_KEY);
                sessionAttr.CompareAndSet(null, session);
            }

            if (channel != null && string.Equals(
                    ConfigurationManager.AppSettings["ServerRole"], "Game", StringComparison.OrdinalIgnoreCase))
                CloseUnauthenticatedClientAfterTimeoutAsync(session);
            
            return session;
        }

        public IdSession GetSessionBy(IChannel channel)
        {
            IAttribute<IdSession> sessionAttr = channel.GetAttribute(SESSION_KEY);
            return sessionAttr.Get();
        }

        public void BindAuthenticatedAccount(IdSession session, long accountId, string authSessionId)
        {
            if (session == null || accountId <= 0 || string.IsNullOrWhiteSpace(authSessionId)) return;
            lock (BindingSync)
            {
                session.accountId = accountId;
                session.authSessionId = authSessionId;
                session.MarkValidActivity();
                if (accountSessions.TryGetValue(accountId, out IdSession previous) && !ReferenceEquals(previous, session))
                    previous.client?.CloseAsync();
                if (!accountSessions.TryAdd(accountId, session)) accountSessions[accountId] = session;
                else boundAccounts++;
            }
        }

        public bool IsCurrentConnection(IdSession session)
        {
            lock (BindingSync)
                return session != null && accountSessions.TryGetValue(session.accountId, out IdSession current) && ReferenceEquals(current, session);
        }

        public void UnbindAuthenticatedAccount(IdSession session)
        {
            if (session == null) return;
            closeAfterResponseSessions.TryRemove(session, out _);
            lock (BindingSync)
            {
                if (accountSessions.TryGetValue(session.accountId, out IdSession current) && ReferenceEquals(current, session))
                {
                    if (accountSessions.TryRemove(session.accountId, out _)) boundAccounts--;
                }
            }
        }

        public void CloseAfterNextResponse(IdSession session)
        {
            if (session != null) closeAfterResponseSessions[session] = 0;
        }

        public bool ConsumeCloseAfterNextResponse(IdSession session)
        {
            return session != null && closeAfterResponseSessions.TryRemove(session, out _);
        }

        private async void CloseUnauthenticatedClientAfterTimeoutAsync(IdSession session)
        {
            int timeoutSeconds = int.TryParse(
                ConfigurationManager.AppSettings["GameAuthenticationTimeoutSeconds"],
                out int configuredSeconds)
                ? Math.Max(1, configuredSeconds)
                : 10;

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(timeoutSeconds));
                if (session?.accountId > 0) return;

                IChannel channel = session?.client;
                if (channel != null && (channel.Active || channel.Open))
                    await channel.CloseAsync();
            }
            catch
            {
                // The channel may already have been closed and disposed.
            }
        }

        public Task KickAllTcpPlayersAsync()
        {
            // Snapshot authenticated channels only. ChannelInactive owns session and scene cleanup.
            var channels = accountSessions.Values
                .Where(s => !s.isWebSocket && !ReferenceEquals(s, GatewaySession))
                .Select(s => s.client)
                .Where(c => c != null && (c.Active || c.Open)).Distinct().ToArray();
            return Task.WhenAll(channels.Select(ClosePlayerAsync));
        }

        private static async Task ClosePlayerAsync(IChannel channel)
        {
            await channel.CloseAsync();
        }

        public void KickSupersededSession(long accountId, string currentAuthSessionId)
        {
            lock (BindingSync)
                if (accountSessions.TryGetValue(accountId, out IdSession session) &&
                    !string.Equals(session.authSessionId, currentAuthSessionId, System.StringComparison.Ordinal))
                    session.client?.CloseAsync();
        }

    }
}

