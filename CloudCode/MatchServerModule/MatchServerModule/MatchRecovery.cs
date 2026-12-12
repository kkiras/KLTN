using System;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using KLTN.CloudCode.Shared;

namespace KLTN.CloudCode.MatchServer
{
    public enum DeploymentState { Unknown, Running, Stopped, Absent }

    public static class MatchRecovery
    {
        public const long GraceMs = 45000;

        // The route is private to its authenticated owner. Membership and final status
        // are always checked against the server-owned match before it is returned.
        public static async Task<string> SaveRouteAsync(FirestoreAdmin db, string player,
            string matchId, string json)
        {
            Validate(player);
            Validate(matchId);
            if (json == null || json.Length > 2048) throw new MatchRejectedException("bad_route");
            var route = JsonNode.Parse(json).AsObject();
            if (route["owner"]?.GetValue<string>() != player ||
                route["matchId"]?.GetValue<string>() != matchId)
                throw new MatchRejectedException("bad_route");
            return await db.RunTransactionAsync(async tx =>
            {
                var fields = FirestoreAdmin.Fields((await tx.GetAsync(MatchRecords.MatchPath(matchId))).document);
                if (!FirestoreAdmin.GetStrings(fields, "players").Contains(player))
                    throw new MatchRejectedException("not_in_match");
                if (FirestoreAdmin.Has(fields, "reportedAt")) return "finished";
                string path = PlayerDirectory.PlayerPath(player) + "/recovery/current";
                var (old, _) = await tx.GetAsync(path);
                string previous = FirestoreAdmin.GetString(FirestoreAdmin.Fields(old), "matchId");
                if (!string.IsNullOrEmpty(previous) && previous != matchId)
                {
                    var previousFields = FirestoreAdmin.Fields(
                        (await tx.GetAsync(MatchRecords.MatchPath(previous))).document);
                    if (previousFields != null && FirestoreAdmin.ParseTimestamp(previousFields["createdAt"]) >
                        FirestoreAdmin.ParseTimestamp(fields["createdAt"])) return "superseded";
                }
                await tx.CommitAsync(new JsonArray { tx.Write(path, new JsonObject {
                    ["matchId"] = FirestoreAdmin.String(matchId),
                    ["route"] = FirestoreAdmin.String(json)
                }) });
                return "saved";
            });
        }

        public static async Task<string> FindRouteAsync(FirestoreAdmin db, string player, long now)
        {
            Validate(player);
            var record = FirestoreAdmin.Fields(
                (await db.GetAsync(PlayerDirectory.PlayerPath(player) + "/recovery/current")).document);
            string id = FirestoreAdmin.GetString(record, "matchId");
            if (string.IsNullOrEmpty(id) || FirestoreAdmin.GetBool(record, "acknowledged")) return "";
            string status = await PlayerAsync(db, id, player, false, now);
            if (status == "won" || status == "lost" || status == "finished") return "";
            return FirestoreAdmin.GetString(record, "route") ?? "";
        }

        public static Task<string> AcknowledgeAsync(FirestoreAdmin db, string player, string id)
        {
            Validate(player);
            Validate(id);
            string path = PlayerDirectory.PlayerPath(player) + "/recovery/current";
            return db.RunTransactionAsync(async tx =>
            {
                var (doc, version) = await tx.GetAsync(path);
                if (FirestoreAdmin.GetString(FirestoreAdmin.Fields(doc), "matchId") == id)
                    await tx.CommitAsync(new JsonArray { tx.Patch(path, new JsonObject {
                        ["acknowledged"] = FirestoreAdmin.Boolean(true)
                    }, version) });
                return "ok";
            });
        }

        // Only the backend clock participates in a host lease decision.
        internal static bool Expired(JsonObject fields, long now)
        {
            long due = FirestoreAdmin.GetLong(fields, "hostDueMs");
            return due > 0 && now >= due;
        }

        public static async Task<string> PlayerAsync(FirestoreAdmin db, string matchId,
            string player, bool surrender, long now, bool includeSettlement = false)
        {
            Validate(matchId);
            string state = await db.RunTransactionAsync(async tx =>
            {
                var (doc, version) = await tx.GetAsync(MatchRecords.MatchPath(matchId));
                var fields = FirestoreAdmin.Fields(doc);
                var players = FirestoreAdmin.GetStrings(fields, "players");
                if (string.IsNullOrEmpty(player) || !players.Contains(player))
                    throw new MatchRejectedException("not_in_match");
                if (FirestoreAdmin.Has(fields, "reportedAt"))
                {
                    string result = Result(fields, player);
                    if (!includeSettlement || result != "server_failure_draw") return result;
                    var receipt = Newtonsoft.Json.JsonConvert.DeserializeObject<ReportResultResponse>(
                        FirestoreAdmin.GetString(fields, "settlement"));
                    var seat = receipt?.Players.Find(p => p.PlayerId == player);
                    if (seat == null) throw new InvalidOperationException("Missing player settlement.");
                    return Newtonsoft.Json.JsonConvert.SerializeObject(new { status = result, matchId, settlement = seat });
                }
                if (Expired(fields, now) && players.Count == 2) return "expired";
                if (!FirestoreAdmin.GetBool(fields, "recoveryActive")) return "preparing";
                if (FirestoreAdmin.Has(fields, "requestedLoser")) return "pending";
                if (!surrender) return "active";
                var update = new JsonObject {
                    ["requestedLoser"] = FirestoreAdmin.String(player),
                    ["surrenderAtMs"] = FirestoreAdmin.Integer(now)
                };
                bool hostLeaving = players.Count == 2 && FirestoreAdmin.GetString(fields, "mode") == "listen"
                    && FirestoreAdmin.GetString(fields, "hostPlayerId") == player;
                if (hostLeaving) update["hostDueMs"] = FirestoreAdmin.Integer(now);
                await tx.CommitAsync(new JsonArray { tx.Patch(MatchRecords.MatchPath(matchId), update, version) });
                if (hostLeaving) return "expired";
                return "pending";
            });
            if (state != "expired") return state;
            await ResolveExpiredAsync(db, matchId, now);
            return await PlayerAsync(db, matchId, player, false, now, includeSettlement);
        }

        private static string Result(JsonObject fields, string player)
        {
            if (FirestoreAdmin.GetString(fields, "finishReason") == "server_failure") return "server_failure_draw";
            string winner = FirestoreAdmin.GetString(fields, "winnerPlayerId");
            if (string.IsNullOrEmpty(winner)) return "finished";
            return winner == player ? "won" : "lost";
        }

        public static async Task<string> PollAsync(FirestoreAdmin db, string id, string host,
            string token, int round, long now)
        {
            Validate(id);
            string result = await db.RunTransactionAsync(async tx =>
            {
                var (doc, version) = await tx.GetAsync(MatchRecords.MatchPath(id));
                var f = FirestoreAdmin.Fields(doc);
                if (host != null) ListenMatchService.CheckHost(f, host);
                else if (f == null || !MatchRecords.TokenMatches(token,
                    FirestoreAdmin.GetString(f, "tokenHash"))) throw new MatchRejectedException("bad_token");
                if (FirestoreAdmin.Has(f, "reportedAt"))
                    return FirestoreAdmin.GetString(f, "decidedLoser") ?? "";
                if (host != null)
                {
                    if (FirestoreAdmin.GetStrings(f, "players").Count < 2) return "waiting";
                    if (Expired(f, now)) return "expired";
                    await tx.CommitAsync(new JsonArray { tx.Patch(MatchRecords.MatchPath(id),
                        new JsonObject {
                            ["recoveryActive"] = FirestoreAdmin.Boolean(true),
                            ["hostDueMs"] = FirestoreAdmin.Integer(
                                Math.Max(FirestoreAdmin.GetLong(f, "hostDueMs"), now + GraceMs)),
                            ["lastRound"] = FirestoreAdmin.Integer(Math.Max(0, round))
                        }, version) });
                }
                else
                {
                    await tx.CommitAsync(new JsonArray { tx.Patch(MatchRecords.MatchPath(id),
                        new JsonObject {
                            ["recoveryActive"] = FirestoreAdmin.Boolean(true),
                            ["dedicatedLastPulseMs"] = FirestoreAdmin.Integer(now),
                            ["dedicatedCheckMs"] = FirestoreAdmin.Integer(now + 15000)
                        }, version) });
                }
                return FirestoreAdmin.GetString(f, "requestedLoser") ?? "";
            });
            if (result != "expired") return result;
            await ResolveExpiredAsync(db, id, now);
            return await PollAsync(db, id, host, token, round, now);
        }

        // Older allocations only stored serverId. In single-match deployments it was the
        // Edgegap request id itself; shared servers stored the mapping in servers/{id}.
        internal static async Task<string> DeploymentAsync(FirestoreAdmin db, JsonObject fields)
        {
            string deployment = FirestoreAdmin.GetString(fields, "deploymentId");
            if (!string.IsNullOrEmpty(deployment)) return deployment;
            string server = FirestoreAdmin.GetString(fields, "serverId");
            if (string.IsNullOrEmpty(server)) return null;
            var record = FirestoreAdmin.Fields((await db.GetAsync(ServerRecords.ServerPath(server))).document);
            return record == null ? server : FirestoreAdmin.GetString(record, "deploymentId");
        }

        public static async Task<string> VerifyDedicatedAsync(FirestoreAdmin db, string id, long now,
            Func<string, string, Task<DeploymentState>> probe)
        {
            var fields = FirestoreAdmin.Fields((await db.GetAsync(MatchRecords.MatchPath(id))).document);
            var players = FirestoreAdmin.GetStrings(fields, "players");
            if (FirestoreAdmin.Has(fields, "reportedAt")) return "settled";
            if (players.Count != 2 ||
                !FirestoreAdmin.GetBool(fields, "recoveryActive") ||
                FirestoreAdmin.GetString(fields, "mode") == "listen") return null;
            string deployment = await DeploymentAsync(db, fields);
            if (string.IsNullOrEmpty(deployment)) return "verifying";
            long pulse = FirestoreAdmin.GetLong(fields, "dedicatedLastPulseMs");
            bool recent = pulse > 0 && now - pulse < 15000;
            var state = await probe(deployment, FirestoreAdmin.GetString(fields, "readyDeploymentProof"));
            if (state == DeploymentState.Running) return recent || pulse == 0 ? null : "verifying";
            if (state == DeploymentState.Unknown || state == DeploymentState.Absent && (recent || pulse == 0))
                return "verifying";
            var result = await MatchService.ReportServerFailureAsync(db, new MatchService.Report {
                MatchId = id, HostPlayerId = players[0], GuestPlayerId = players[1],
                MatchStartedUtcMs = FirestoreAdmin.ParseTimestamp(fields["createdAt"])
            }, deployment, now, state == DeploymentState.Absent);
            return result.Players.Count == 2 ? "settled" : "verifying";
        }

        public static async Task SweepAsync(FirestoreAdmin db, long now,
            Func<string, string, Task<DeploymentState>> probe = null)
        {
            var due = await db.DueMatchesAsync("hostDueMs", now);
            await Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = 4 },
                async (id, _) => await ResolveExpiredAsync(db, id, now));
            if (probe == null) return;
            var dedicated = await db.DueMatchesAsync("dedicatedCheckMs", now);
            var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
            await Parallel.ForEachAsync(dedicated, new ParallelOptions { MaxDegreeOfParallelism = 4 },
                async (id, _) =>
                {
                    try
                    {
                        // Rotate outstanding matches through the bounded query, including when
                        // the provider is unavailable. A new server pulse owns the next deadline.
                        bool dueForCheck = await db.RunTransactionAsync(async tx =>
                        {
                            string path = MatchRecords.MatchPath(id);
                            var (doc, version) = await tx.GetAsync(path);
                            long check = FirestoreAdmin.GetLong(FirestoreAdmin.Fields(doc), "dedicatedCheckMs");
                            if (check <= 0 || check > now) return false;
                            await tx.CommitAsync(new JsonArray { tx.Patch(path, new JsonObject {
                                ["dedicatedCheckMs"] = FirestoreAdmin.Integer(now + 60000)
                            }, version) });
                            return true;
                        });
                        if (dueForCheck) await VerifyDedicatedAsync(db, id, now, probe);
                    }
                    catch (Exception ex) { errors.Enqueue(ex); }
                });
            if (!errors.IsEmpty) throw new AggregateException(errors);
        }

        private static async Task ResolveExpiredAsync(FirestoreAdmin db, string id, long now)
        {
            var (doc, _) = await db.GetAsync(MatchRecords.MatchPath(id));
            var f = FirestoreAdmin.Fields(doc);
            var players = FirestoreAdmin.GetStrings(f, "players");
            if (!Expired(f, now) || FirestoreAdmin.Has(f, "reportedAt") || players.Count != 2) return;
            await MatchService.ReportExpiredAsync(db, new MatchService.Report {
                MatchId = id, HostPlayerId = players[0], GuestPlayerId = players[1],
                Outcome = "GuestWon", SurrenderedPlayerId = players[0],
                RoundNumber = (int)FirestoreAdmin.GetLong(f, "lastRound"),
                MatchStartedUtcMs = FirestoreAdmin.ParseTimestamp(f["createdAt"])
            }, now);
        }

        private static void Validate(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || id.Length > 128 || id.Contains("/")
                || id == "." || id == ".." || Uri.EscapeDataString(id) != id)
                throw new MatchRejectedException("bad_match_id");
        }
    }
}
