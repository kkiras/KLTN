using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using KLTN.CloudCode.Shared;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace KLTN.CloudCode.MatchServer
{
    public static class EdgegapDeploymentStatus
    {
        public static async Task<DeploymentState> ReadAsync(HttpClient http, string id, string proof, string token)
        {
            async Task<HttpResponseMessage> GetAsync(string relative)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.edgegap.com/v1/" + relative);
                request.Headers.TryAddWithoutValidation("Authorization", token);
                return await http.SendAsync(request);
            }

            using var response = await GetAsync("status/" + Uri.EscapeDataString(id));
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var data = JObject.Parse(await response.Content.ReadAsStringAsync());
                if ((string)data["request_id"] != id) return DeploymentState.Unknown;
                string status = ((string)data["current_status"])?.ToUpperInvariant();
                if (status?.StartsWith("STATUS.", StringComparison.Ordinal) == true) status = status.Substring(7);
                return status switch {
                    "READY" => DeploymentState.Running,
                    "TERMINATED" or "TERMINATING" or "ERROR" => DeploymentState.Stopped,
                    _ => DeploymentState.Unknown
                };
            }
            if (response.StatusCode != HttpStatusCode.NotFound && response.StatusCode != HttpStatusCode.Gone &&
                response.StatusCode != HttpStatusCode.BadRequest) return DeploymentState.Unknown;
            // A removed deployment may no longer have a status document. Check the active inventory
            // using the credential that actually observed this id READY during allocation.
            if (!MatchRecords.TokenMatches(id + ":" + token, proof)) return DeploymentState.Unknown;
            string filter = JsonConvert.SerializeObject(new {
                filters = new[] { new { field = "request_id", @operator = "eq", value = id } }
            });
            using var list = await GetAsync("deployments?query=" + Uri.EscapeDataString(filter));
            if (list.StatusCode != HttpStatusCode.OK) return DeploymentState.Unknown;
            var result = JObject.Parse(await list.Content.ReadAsStringAsync());
            return result["data"] is JArray entries && entries.Count == 0 &&
                result["total_count"]?.Type == JTokenType.Integer && (long)result["total_count"] == 0
                ? DeploymentState.Absent : DeploymentState.Unknown;
        }
    }
}
