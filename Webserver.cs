using System.Data;
using System.Net;
using System.Text;
using System.Text.Json;

namespace AniDownloaderTerminal
{
    public class Webserver
    {
        private string url = $"http://{Settings.ListeningIP}:{Settings.WebserverPort}/";
        private string pageData = string.Empty;

        private Dictionary<string, DateTime> lastReAuthTimes = new Dictionary<string, DateTime>();
        private Dictionary<string, bool> forcingReAuth = new Dictionary<string, bool>();

        public async Task HandleIncomingConnections(HttpListener listener)
        {
            bool runServer = true;

            Global.TaskAdmin.Logger.EX_Log($"Web server started.", "HandleIncomingConnections");
            while (runServer)
            {
                if (listener is null)
                {
                    runServer = false;
                    return;
                }
                string disableSubmit = !runServer ? "disabled" : "";

                HttpListenerContext ctx = await listener.GetContextAsync();
                HttpListenerRequest req = ctx.Request;
                HttpListenerResponse resp = ctx.Response;

                if (req is null) return;


                /* WIP: BASIC SECURITY 
                // IP Restriction: Get remote IP
                IPAddress remoteIp = ctx.Request.RemoteEndPoint.Address;
                if (remoteIp.IsIPv4MappedToIPv6) remoteIp = remoteIp.MapToIPv4();  // Handle IPv6-mapped IPv4

                // Allow loopback
                if (!remoteIp.Equals(IPAddress.Loopback) || !remoteIp.Equals(IPAddress.IPv6Loopback))
                {
                    // Get local IPv4 subnet prefix (e.g., "192.168.1.")
                    var localAddresses = Dns.GetHostEntry(Dns.GetHostName()).AddressList
                        .Where(addr => addr.AddressFamily == AddressFamily.InterNetwork)  // IPv4 only
                        .ToArray();

                    if (localAddresses.Length == 0)
                    {
                        // No local IPv4 found; log and deny
                        resp.StatusCode = 403;  // Forbidden
                        resp.Close();
                        continue;
                    }

                    // Assume first local IPv4 and /24 subnet
                    string localIp = localAddresses[0].ToString();
                    string subnetPrefix = string.Join(".", localIp.Split('.').Take(3)) + ".";

                    string remoteIpStr = remoteIp.ToString();
                    if (!remoteIpStr.StartsWith(subnetPrefix))
                    {
                        Global.TaskAdmin.Logger.EX_Log($"Access denied from IP: {remoteIpStr}", "HandleIncomingConnections");
                        resp.StatusCode = 403;  // Forbidden
                        resp.Close();
                        continue;
                    }
                }

               
                */

                // Validate Basic Auth credentials
                if (ctx.User == null || ctx.User.Identity == null || !ctx.User.Identity.IsAuthenticated)
                {
                    resp.StatusCode = 401; // Unauthorized
                    resp.Headers.Add("WWW-Authenticate", "Basic realm=\"Secure Area\"");
                    resp.Close();
                    continue;
                }
                HttpListenerBasicIdentity identity = (HttpListenerBasicIdentity)ctx.User.Identity;
                string username = identity.Name; // From settings
                string password = identity.Password; // From settings
                if (username != Settings.UserName || password != Settings.Password)
                {
                    resp.StatusCode = 401; // Unauthorized
                    resp.Headers.Add("WWW-Authenticate", "Basic realm=\"Secure Area\"");
                    resp.Close();
                    continue;
                }

                IPAddress remoteIp = ctx.Request.RemoteEndPoint.Address;
                if (remoteIp.IsIPv4MappedToIPv6) remoteIp = remoteIp.MapToIPv4();

                // NEW: Force re-auth logic (credentials are valid at this point)
                string ipKey = remoteIp.ToString();
                if (!lastReAuthTimes.TryGetValue(ipKey, out DateTime lastTime) || DateTime.Now - lastTime > TimeSpan.FromHours(24))
                {
                    if (!forcingReAuth.TryGetValue(ipKey, out bool isForcing) || !isForcing)
                    {
                        forcingReAuth[ipKey] = true;
                        resp.StatusCode = 401;
                        resp.Headers.Add("WWW-Authenticate", "Basic realm=\"Secure Area\"");
                        resp.Close();
                        continue;
                    }
                    else
                    {
                        forcingReAuth.Remove(ipKey); // Clean up
                        lastReAuthTimes[ipKey] = DateTime.Now;
                        // Proceed to handle the request
                    }
                }
                else
                {
                    // Proceed to handle the request
                }

                string responseData = string.Empty;
                string? path = req.Url?.AbsolutePath;

                // ---- Fast paths: do NOT rebuild the settings page (was the main cause of
                // slow /status polling after status-table work got heavier). ----
                if (path == "/status")
                {
                    // Always serve the last published snapshot — never blocks on
                    // CurrentStatusTable and never returns empty due to lock contention.
                    responseData = Global.GetStatusHtmlSnapshot();
                    byte[] statusBytes = Encoding.UTF8.GetBytes(responseData);
                    resp.ContentType = "text/html";
                    resp.ContentEncoding = Encoding.UTF8;
                    resp.ContentLength64 = statusBytes.LongLength;
                    await resp.OutputStream.WriteAsync(statusBytes);
                    resp.Close();
                    continue;
                }

                if (path == "/currentoperation")
                {
                    try
                    {
                        Global.CurrentOpsQueue.TryPeek(out var peek);
                        responseData = peek ?? string.Empty;
                    }
                    catch (Exception ex)
                    {
                        Global.TaskAdmin.Logger.EX_Log($"currentoperation Error: {ex.Message}", "HandleIncomingConnections");
                    }
                    byte[] opBytes = Encoding.UTF8.GetBytes(responseData);
                    resp.ContentType = "text/html";
                    resp.ContentEncoding = Encoding.UTF8;
                    resp.ContentLength64 = opBytes.LongLength;
                    await resp.OutputStream.WriteAsync(opBytes);
                    resp.Close();
                    continue;
                }

                if (path == "/logs")
                {
                    responseData = ConvertLatestLogsToHTML(200);
                    byte[] logBytes = Encoding.UTF8.GetBytes(responseData);
                    resp.ContentType = "text/html";
                    resp.ContentEncoding = Encoding.UTF8;
                    resp.ContentLength64 = logBytes.LongLength;
                    await resp.OutputStream.WriteAsync(logBytes);
                    resp.Close();
                    continue;
                }

                if (path == "/warnings")
                {
                    responseData = GetLanguageWarningsHtml();
                    byte[] warnBytes = Encoding.UTF8.GetBytes(responseData);
                    resp.ContentType = "text/html";
                    resp.ContentEncoding = Encoding.UTF8;
                    resp.ContentLength64 = warnBytes.LongLength;
                    await resp.OutputStream.WriteAsync(warnBytes);
                    resp.Close();
                    continue;
                }

                if (path == "/api/status")
                {
                    string json = BuildStatusJson();
                    byte[] jsonBytes = Encoding.UTF8.GetBytes(json);
                    resp.ContentType = "application/json";
                    resp.ContentEncoding = Encoding.UTF8;
                    resp.ContentLength64 = jsonBytes.LongLength;
                    await resp.OutputStream.WriteAsync(jsonBytes);
                    resp.Close();
                    continue;
                }

                if (path == "/style.css")
                {
                    responseData = File.ReadAllText(Path.Join(Global.Exepath, "style.css"));
                    byte[] cssBytes = Encoding.UTF8.GetBytes(responseData);
                    resp.ContentType = "text/css";
                    resp.ContentEncoding = Encoding.UTF8;
                    resp.ContentLength64 = cssBytes.LongLength;
                    await resp.OutputStream.WriteAsync(cssBytes);
                    resp.Close();
                    continue;
                }

                if ((req.HttpMethod == "POST") && (req.Url != null) && (req.Url.AbsolutePath == "/update"))
                {
                    using var reader = new StreamReader(req.InputStream, req.ContentEncoding);
                    string text = reader.ReadToEnd();
                    string[] webParams = [.. text.Split("&").Select(x => System.Web.HttpUtility.UrlDecode(x))];

                    Dictionary<int, WebTable> paramsDic = [];
                    try
                    {
                        foreach (string postParam in webParams)
                        {
                            string[] subparams = postParam.Split("=", 2, StringSplitOptions.None);
                            string paramVal = subparams[1];
                            int paramID = int.Parse(subparams[0].Split("-")[1]);
                            string paramName = subparams[0].Split("-")[0].Trim();

                            if (!paramsDic.TryGetValue(paramID, out WebTable? value))
                            {                             
                                if (value == null) paramsDic.Add(paramID, new WebTable());
                            }

                            switch (paramName)
                            {
                                case "Name":
                                    paramsDic[paramID].Name = paramVal;
                                    break;
                                case "Path":
                                    paramsDic[paramID].Path = paramVal;
                                    break;
                                case "Offset":
                                    paramsDic[paramID].Offset = paramVal;
                                    break;
                                case "Filter":
                                    paramsDic[paramID].Filter = paramVal;
                                    break;
                                case "InclusiveFilter":
                                    paramsDic[paramID].InclusiveFilter = paramVal;
                                    break;
                                default:
                                    break;
                            }
                        }


                        lock (Global.SeriesTable)
                        {
                            Global.SeriesTable.Rows.Clear();
                            foreach (KeyValuePair<int, WebTable> pair in paramsDic)
                            {
                                Global.SeriesTable.Rows.Add(pair.Value.Name, pair.Value.Path, pair.Value.Offset, pair.Value.Filter, pair.Value.InclusiveFilter);
                            }
                            Global.SeriesTable.WriteXml(Global.SeriesTableFilePath, XmlWriteMode.WriteSchema);
                        }

                    }
                    catch (Exception ex)
                    {
                        Global.TaskAdmin.Logger.EX_Log($"Error handling POST data.", "HandleIncomingConnections");
                        Global.TaskAdmin.Logger.EX_Log($"Ex: {ex.Message}", "HandleIncomingConnections");
                    }
                }

                if ((req.HttpMethod == "POST") && (req.Url != null) && (req.Url.AbsolutePath == "/settings"))
                {
                    using var reader = new StreamReader(req.InputStream, req.ContentEncoding);
                    string text = reader.ReadToEnd();
                    string[] webParams = [.. text.Split("&").Select(x => System.Web.HttpUtility.UrlDecode(x))];
                    File.WriteAllLines(Global.SettingsPath, webParams);
                    Program.Settings.LoadAndValidateSettingsFile();
                }

                if ((req.HttpMethod == "POST") && (req.Url != null) && (req.Url.AbsolutePath == "/manualdownload"))
                {
                    await HandleManualDownloadAsync(req, resp);
                    continue;
                }



                pageData = File.ReadAllText(Path.Join(Global.Exepath, "SettingsPage.htm")).Replace("==========TABLE HERE===========", ConvertSeriesDataTableToHTML(Global.SeriesTable));
                pageData = pageData.Replace("MaxFileSizeMb-replace", Settings.MaxFileSizeMb.ToString());
                pageData = pageData.Replace("RPSDelayMs-replace", Settings.RPSDelayMs.ToString());
                pageData = pageData.Replace("TooFewSeeders-replace", Settings.TooFewSeeders.ToString());
                pageData = pageData.Replace("TooOldDays-replace", Settings.TooOldDays.ToString());
                pageData = pageData.Replace("TooNewMinutes-replace", Settings.TooNewMinutes.ToString());
                pageData = pageData.Replace("QualityOverrideHours-replace", Settings.QualityOverrideHours.ToString());
                pageData = pageData.Replace("SeedingTimeHours-replace", Settings.SeedingTimeHours.ToString());
                pageData = pageData.Replace("WebserverPort-replace", Settings.WebserverPort.ToString().Replace("\"", "\\\""));
                pageData = pageData.Replace("SeedingRatio-replace", Settings.SeedingRatio.ToString().Replace("\"", "\\\""));
                if (Settings.UseRatio)
                {
                    pageData = pageData.Replace("<!--UseRatioTrueSelected-->", "selected");
                    pageData = pageData.Replace("<!--UseRatioFalseSelected-->", "");
                }
                else
                {
                    pageData = pageData.Replace("<!--UseRatioTrueSelected-->", "");
                    pageData = pageData.Replace("<!--UseRatioFalseSelected-->", "selected");
                }
                if (Settings.ExcludeBatchReleases)
                {
                    pageData = pageData.Replace("<!--ExcludeBatchReleasesTrueSelected-->", "selected");
                    pageData = pageData.Replace("<!--ExcludeBatchReleasesFalseSelected-->", "");
                }
                else
                {
                    pageData = pageData.Replace("<!--ExcludeBatchReleasesTrueSelected-->", "");
                    pageData = pageData.Replace("<!--ExcludeBatchReleasesFalseSelected-->", "selected");
                }
                if (Settings.EnableWebServer)
                {
                    pageData = pageData.Replace("<!--EnableWebServerTrueSelected-->", "selected");
                    pageData = pageData.Replace("<!--EnableWebServerFalseSelected-->", "");
                }
                else
                {
                    pageData = pageData.Replace("<!--EnableWebServerTrueSelected-->", "");
                    pageData = pageData.Replace("<!--EnableWebServerFalseSelected-->", "selected");
                }
                if (Settings.UseTranscodingHWAccel)
                {
                    pageData = pageData.Replace("<!--UseTranscodingHWAccelTrueSelected-->", "selected");
                    pageData = pageData.Replace("<!--UseTranscodingHWAccelFalseSelected-->", "");
                }
                else
                {
                    pageData = pageData.Replace("<!--UseTranscodingHWAccelTrueSelected-->", "");
                    pageData = pageData.Replace("<!--UseTranscodingHWAccelFalseSelected-->", "selected");
                }
                if (Settings.EnableExistingVideoScanAndOptimize)
                {
                    pageData = pageData.Replace("<!--EnableExistingVideoScanAndOptimizeTrueSelected-->", "selected");
                    pageData = pageData.Replace("<!--EnableExistingVideoScanAndOptimizeFalseSelected-->", "");
                }
                else
                {
                    pageData = pageData.Replace("<!--EnableExistingVideoScanAndOptimizeTrueSelected-->", "");
                    pageData = pageData.Replace("<!--EnableExistingVideoScanAndOptimizeFalseSelected-->", "selected");
                }
                if (Settings.EnableMissingEpisodeSearch)
                {
                    pageData = pageData.Replace("<!--EnableMissingEpisodeSearchTrueSelected-->", "selected");
                    pageData = pageData.Replace("<!--EnableMissingEpisodeSearchFalseSelected-->", "");
                }
                else
                {
                    pageData = pageData.Replace("<!--EnableMissingEpisodeSearchTrueSelected-->", "");
                    pageData = pageData.Replace("<!--EnableMissingEpisodeSearchFalseSelected-->", "selected");
                }
                if (Settings.EnableCorruptedFileQuarantineAndRedownload)
                {
                    pageData = pageData.Replace("<!--EnableCorruptedFileQuarantineAndRedownloadTrueSelected-->", "selected");
                    pageData = pageData.Replace("<!--EnableCorruptedFileQuarantineAndRedownloadFalseSelected-->", "");
                }
                else
                {
                    pageData = pageData.Replace("<!--EnableCorruptedFileQuarantineAndRedownloadTrueSelected-->", "");
                    pageData = pageData.Replace("<!--EnableCorruptedFileQuarantineAndRedownloadFalseSelected-->", "selected");
                }
                if (Settings.EnableMissingAndCorruptedScanOnSearchPaths)
                {
                    pageData = pageData.Replace("EnableMissingAndCorruptedScanOnSearchPathsTrueSelected", "selected");
                    pageData = pageData.Replace("EnableMissingAndCorruptedScanOnSearchPathsFalseSelected", "");
                }
                else
                {
                    pageData = pageData.Replace("EnableMissingAndCorruptedScanOnSearchPathsTrueSelected", "");
                    pageData = pageData.Replace("EnableMissingAndCorruptedScanOnSearchPathsFalseSelected", "selected");
                }
                if (Settings.ExtractSubtitlesAfterEncode)
                {
                    pageData = pageData.Replace("<!--ExtractSubtitlesAfterEncodeTrueSelected-->", "selected");
                    pageData = pageData.Replace("<!--ExtractSubtitlesAfterEncodeFalseSelected-->", "");
                }
                else
                {
                    pageData = pageData.Replace("<!--ExtractSubtitlesAfterEncodeTrueSelected-->", "");
                    pageData = pageData.Replace("<!--ExtractSubtitlesAfterEncodeFalseSelected-->", "selected");
                }
                string preferredCodec = Settings.PreferredVideoCodec?.Trim().ToLowerInvariant() ?? "h264";
                if (preferredCodec == "hevc" || preferredCodec == "h265")
                {
                    pageData = pageData.Replace("<!--PreferredVideoCodecHevcSelected-->", "selected");
                    pageData = pageData.Replace("<!--PreferredVideoCodecH264Selected-->", "");
                }
                else
                {
                    pageData = pageData.Replace("<!--PreferredVideoCodecH264Selected-->", "selected");
                    pageData = pageData.Replace("<!--PreferredVideoCodecHevcSelected-->", "");
                }
                string preferredContainer = Settings.PreferredContainer?.Trim().ToLowerInvariant() ?? "mkv";
                if (preferredContainer == "mp4")
                {
                    pageData = pageData.Replace("<!--PreferredContainerMp4Selected-->", "selected");
                    pageData = pageData.Replace("<!--PreferredContainerMkvSelected-->", "");
                }
                else
                {
                    pageData = pageData.Replace("<!--PreferredContainerMkvSelected-->", "selected");
                    pageData = pageData.Replace("<!--PreferredContainerMp4Selected-->", "");
                }

                string minimumQuality = Settings.NormalizeMinimumDownloadQuality(Settings.MinimumDownloadQuality);
                pageData = pageData.Replace("<!--MinimumDownloadQualityLt480Selected-->", minimumQuality == "<480p" ? "selected" : "");
                pageData = pageData.Replace("<!--MinimumDownloadQuality480Selected-->", minimumQuality == "480p" ? "selected" : "");
                pageData = pageData.Replace("<!--MinimumDownloadQuality720Selected-->", minimumQuality == "720p" ? "selected" : "");
                pageData = pageData.Replace("<!--MinimumDownloadQuality1080Selected-->", minimumQuality == "1080p" ? "selected" : "");
                pageData = pageData.Replace("<!--MinimumDownloadQuality2KSelected-->", minimumQuality == "2K" ? "selected" : "");
                pageData = pageData.Replace("<!--MinimumDownloadQuality4KSelected-->", minimumQuality == "4K" ? "selected" : "");

                if (Settings.UseCustomLanguage)
                {
                    pageData = pageData.Replace("<!--UseCustomLanguageTrueSelected-->", "selected");
                    pageData = pageData.Replace("<!--UseCustomLanguageFalseSelected-->", "");
                }
                else
                {
                    pageData = pageData.Replace("<!--UseCustomLanguageTrueSelected-->", "");
                    pageData = pageData.Replace("<!--UseCustomLanguageFalseSelected-->", "selected");
                }
                if (Settings.UseSecondaryLanguageWhenNoPreferred)
                {
                    pageData = pageData.Replace("<!--UseSecondaryLanguageWhenNoPreferredTrueSelected-->", "selected");
                    pageData = pageData.Replace("<!--UseSecondaryLanguageWhenNoPreferredFalseSelected-->", "");
                }
                else
                {
                    pageData = pageData.Replace("<!--UseSecondaryLanguageWhenNoPreferredTrueSelected-->", "");
                    pageData = pageData.Replace("<!--UseSecondaryLanguageWhenNoPreferredFalseSelected-->", "selected");
                }

                pageData = pageData.Replace("ListeningIP-replace", Settings.ListeningIP.ToString());
                pageData = pageData.Replace("DefaultPath-replace", Settings.DefaultPath.ToString().Replace("\"", "&quot;"));
                pageData = pageData.Replace("NeedsConvertFileName-replace", Settings.NeedsConvertFileName.ToString().Replace("\"", "&quot;"));
                pageData = pageData.Replace("SearchPaths-replace", String.Join(";", Settings.SearchPaths).Replace("\"", "&quot;"));
                pageData = pageData.Replace("UncensoredEpisodeRegex-replace", Settings.UncensoredEpisodeRegex.ToString().Replace("\"", "&quot;"));
                pageData = pageData.Replace("CustomLanguageNameRegex-replace", Settings.CustomLanguageNameRegex.ToString().Replace("\"", "&quot;"));
                pageData = pageData.Replace("CustomLanguageDescriptionRegex-replace", Settings.CustomLanguageDescriptionRegex.ToString().Replace("\"", "&quot;"));
                pageData = pageData.Replace("SecondaryLanguageNameRegex-replace", Settings.SecondaryLanguageNameRegex.ToString().Replace("\"", "&quot;"));
                pageData = pageData.Replace("SecondaryLanguageDescriptionRegex-replace", Settings.SecondaryLanguageDescriptionRegex.ToString().Replace("\"", "&quot;"));
                pageData = pageData.Replace("SecondaryLanguageDelayDays-replace", Settings.SecondaryLanguageDelayDays.ToString());
                pageData = pageData.Replace("OutputTranscodeCommandLineArguments-replace", Settings.OutputTranscodeCommandLineArguments.ToString().Replace("\"", "&quot;"));
                pageData = pageData.Replace("VerifiedH264MarkerSuffix-replace", Settings.VerifiedH264MarkerSuffix.ToString().Replace("\"", "&quot;"));
                pageData = pageData.Replace("WorkerClaimFileName-replace", Settings.WorkerClaimFileName.ToString().Replace("\"", "&quot;"));
                pageData = pageData.Replace("WorkerClaimStaleSeconds-replace", Settings.WorkerClaimStaleSeconds.ToString());
                pageData = pageData.Replace("WorkerId-replace", Settings.WorkerId.ToString().Replace("\"", "&quot;"));
                pageData = pageData.Replace("WorkerScanIntervalMs-replace", Settings.WorkerScanIntervalMs.ToString());
                pageData = pageData.Replace("WorkerClaimRefreshMs-replace", Settings.WorkerClaimRefreshMs.ToString());
                pageData = pageData.Replace("UserName-replace", Settings.UserName.ToString().Replace("\"", "&quot;"));
                pageData = pageData.Replace("Password-replace", Settings.Password.ToString().Replace("\"", "&quot;"));
                responseData = pageData;
                resp.ContentType = "text/html";

                if (!Settings.EnableWebServer)
                {
                    runServer = false;
                }

                if ($"http://{Settings.ListeningIP}:{Settings.WebserverPort}/" != url)
                {
                    runServer = false;
                }

                byte[] data = Encoding.UTF8.GetBytes(responseData);
                resp.ContentEncoding = Encoding.UTF8;
                resp.ContentLength64 = data.LongLength;
                await resp.OutputStream.WriteAsync(data);
                resp.Close();

            }
            Global.TaskAdmin.Logger.EX_Log($"Web server closed.", "HandleIncomingConnections");
        }

        private class WebTable
        {
            public string Name = string.Empty;
            public string Path = string.Empty;
            public string Offset = string.Empty;
            public string Filter = string.Empty;
            public string InclusiveFilter = "False";
        }

        public void Init()
        {

            var timer = new System.Timers.Timer(TimeSpan.FromHours(24).TotalMilliseconds);
            timer.Elapsed += (sender, e) => { lastReAuthTimes.Clear(); forcingReAuth.Clear(); };
            timer.AutoReset = true;
            timer.Start();

            bool WebServer()
            {
                if (!Settings.EnableWebServer) return true;
                url = $"http://{Settings.ListeningIP}:{Settings.WebserverPort}/";
                using HttpListener listener = new();
                try
                {
                    listener.Prefixes.Add(url);
                    listener.AuthenticationSchemes = AuthenticationSchemes.Basic;
                    listener.Start();
                    // Handle requests
                    Task listenTask = HandleIncomingConnections(listener);
                    listenTask.GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    Global.TaskAdmin.Logger.EX_Log($"Web server cannot start: {ex.Message}", "GetAvailableSeriesEpisodes");
                    listener.Close();
                    return false;
                }
                listener.Close();
                return true;
            }
            Global.TaskAdmin.NewTask("WebServer", "WebServer", WebServer, 1000, true, true);
        }

        /// <summary>
        /// Builds a compact JSON snapshot of current operation, download status rows,
        /// recent logs, series count, and language warnings for external agents and tools.
        /// Uses short locks and existing snapshots so polling stays cheap.
        /// </summary>
        /// <returns>JSON object string ready to send with Content-Type application/json.</returns>
        private static string BuildStatusJson()
        {
            string currentOperation = string.Empty;
            try
            {
                Global.CurrentOpsQueue.TryPeek(out string? peek);
                currentOperation = peek ?? string.Empty;
            }
            catch (Exception ex)
            {
                Global.TaskAdmin.Logger.EX_Log($"BuildStatusJson currentoperation: {ex.Message}", "BuildStatusJson");
            }

            List<object> statusRows = [];
            bool statusLockTaken = false;
            try
            {
                System.Threading.Monitor.TryEnter(Global.CurrentStatusTable, 50, ref statusLockTaken);
                if (statusLockTaken)
                {
                    foreach (DataRow row in Global.CurrentStatusTable.Rows)
                    {
                        statusRows.Add(new
                        {
                            torrentId = row["Torrent ID"]?.ToString() ?? string.Empty,
                            episode = row["Episode"]?.ToString() ?? string.Empty,
                            status = row["Status"]?.ToString() ?? string.Empty,
                            progress = row["Progress"]?.ToString() ?? string.Empty
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Global.TaskAdmin.Logger.EX_Log($"BuildStatusJson status table: {ex.Message}", "BuildStatusJson");
            }
            finally
            {
                if (statusLockTaken)
                    System.Threading.Monitor.Exit(Global.CurrentStatusTable);
            }

            List<object> recentLogs = [];
            TaskAdmin.Utility.SimpleLogger logger = Global.TaskAdmin.Logger;
            bool logLockTaken = false;
            try
            {
                System.Threading.Monitor.TryEnter(logger.Logdata, 50, ref logLockTaken);
                if (logLockTaken)
                {
                    int maxLogs = 50;
                    int start = Math.Max(0, logger.Logdata.Count - maxLogs);
                    for (int i = logger.Logdata.Count - 1; i >= start; i--)
                    {
                        string[] entry = logger.Logdata[i];
                        if (entry == null || entry.Length < 5)
                            continue;
                        recentLogs.Add(new
                        {
                            time = entry[0] ?? string.Empty,
                            message = entry[1] ?? string.Empty,
                            source = entry[2] ?? string.Empty,
                            type = entry[4] ?? string.Empty
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Global.TaskAdmin.Logger.EX_Log($"BuildStatusJson logs: {ex.Message}", "BuildStatusJson");
            }
            finally
            {
                if (logLockTaken)
                    System.Threading.Monitor.Exit(logger.Logdata);
            }

            int seriesCount = 0;
            lock (Global.SeriesTable)
            {
                seriesCount = Global.SeriesTable.Rows.Count;
            }

            List<string> languageWarnings = [];
            try
            {
                string warningsPath = Path.Join(Global.Exepath, "language_warnings.txt");
                if (File.Exists(warningsPath))
                {
                    string[] lines = File.ReadAllLines(warningsPath);
                    foreach (string line in lines)
                    {
                        if (!string.IsNullOrWhiteSpace(line))
                            languageWarnings.Add(line.Trim());
                    }
                }
            }
            catch (Exception ex)
            {
                Global.TaskAdmin.Logger.EX_Log($"BuildStatusJson warnings: {ex.Message}", "BuildStatusJson");
            }

            object payload = new
            {
                currentOperation,
                statusRows,
                recentLogs,
                seriesCount,
                languageWarnings
            };

            return JsonSerializer.Serialize(payload);
        }

        private static string ConvertSeriesDataTableToHTML(DataTable table)
        {
            DataTable dt;
            lock (table)
            {
                dt = table.Copy(); //Copy the dataTable to avoid collection modified exceptions.
            }

            string html = $"<table id=\"{dt.TableName}\" class=\"table series-table\">";
            html += "<colgroup>";
            for (int i = 0; i < dt.Columns.Count; i++)
            {
                string colName = dt.Columns[i].ColumnName;
                string width = "auto";
                if (colName == "Offset")
                    width = "70px";
                else if (colName == "InclusiveFilter")
                    width = "90px";
                else if (colName == "Name")
                    width = "22%";
                else if (colName == "Path")
                    width = "32%";
                else if (colName == "Filter")
                    width = "28%";
                html += $"<col style=\"width:{width};\" data-col=\"{colName}\">";
            }
            html += "<col style=\"width:40px;\" data-col=\"Actions\">";
            html += "</colgroup>";
            html += "<thead>";
            html += "<tr>";
            for (int i = 0; i < dt.Columns.Count; i++)
            {
                string colName = dt.Columns[i].ColumnName;
                string extraClass = (colName == "Offset" || colName == "InclusiveFilter") ? " class=\"narrow-col\"" : "";
                html += $"<th scope=\"col\"{extraClass}>{colName}</th>";
            }
            html += "<th scope=\"col\" class=\"narrow-col\">Actions</th>";
            html += "</tr>";
            html += "</thead>";

            html += "<tbody id=\"Series_Body\">";
            for (int i = 0; i < dt.Rows.Count; i++)
            {
                html += $"<tr id=\"sr_{i}\">";
                for (int j = 0; j < dt.Columns.Count; j++)
                {
                    string columnName = dt.Columns[j].ColumnName;
                    string cellValue = dt.Rows[i][j]?.ToString() ?? string.Empty;
                    if (columnName == "InclusiveFilter")
                    {
                        string checkedAttribute = string.Equals(cellValue, "True", StringComparison.OrdinalIgnoreCase) ? " checked" : string.Empty;
                        html += $"<td class=\"narrow-col\"><input type=\"checkbox\" name=\"InclusiveFilter-{i}\" value=\"True\"{checkedAttribute}/></td>";
                    }
                    else if (columnName == "Offset")
                    {
                        html += $"<td class=\"narrow-col\"><input class=\"narrow-input\" type=\"number\" name=\"{columnName}-{i}\" value=\"{cellValue}\" step=\"1\"/></td>";
                    }
                    else
                    {
                        html += $"<td><input class=\"series-input\" type=\"text\" name=\"{columnName}-{i}\" value=\"{cellValue}\"/></td>";
                    }
                }

                html += $"<td class=\"narrow-col\"><button id=\"del-{i}\" type=\"button\" class=\"btn-danger-sm\" onclick=\"deleteRow({i})\">x</button></td>";
                html += "</tr>";
            }
            html += "</tbody>";
            html += "</table>";
            return html;
        }

        public static string ConvertStatusDataTableToHTML(DataTable table)
        {
            // Snapshot under lock as briefly as possible so the 200ms status updater
            // and the web poller do not block each other for long.
            DataTable dt;
            bool lockTaken = false;
            try
            {
                // Prefer not to stall the HTTP response if the updater is mid-rebuild.
                Monitor.TryEnter(table, 50, ref lockTaken);
                if (!lockTaken)
                    return string.Empty; // client will refresh on next poll
                dt = table.Copy();
            }
            finally
            {
                if (lockTaken)
                    Monitor.Exit(table);
            }

            var sb = new StringBuilder(dt.Rows.Count * 128);
            for (int i = 0; i < dt.Rows.Count; i++)
            {
                sb.Append("<tr id=\"sr_").Append(i).Append("\">");
                for (int j = 0; j < dt.Columns.Count; j++)
                {
                    sb.Append("<td style=\"width:inherit; padding:inherit; box-sizing:border-box; text-align:left;\">")
                      .Append(System.Net.WebUtility.HtmlEncode(dt.Rows[i][j]?.ToString() ?? string.Empty))
                      .Append("</td>");
                }
                sb.Append("</tr>");
            }
            return sb.ToString();
        }

        /// <summary>
        /// Builds HTML table rows for the most recent log entries (newest first).
        /// Used by the web UI Logs tab. Takes a short lock only long enough to snapshot the in-memory list.
        /// </summary>
        /// <param name="maxEntries">Maximum number of newest entries to return.</param>
        /// <returns>HTML table-row fragments ready for insertion into a tbody.</returns>
        public static string ConvertLatestLogsToHTML(int maxEntries = 200)
        {
            TaskAdmin.Utility.SimpleLogger logger = Global.TaskAdmin.Logger;
            List<string[]> snapshot;
            bool lockTaken = false;
            try
            {
                System.Threading.Monitor.TryEnter(logger.Logdata, 50, ref lockTaken);
                if (!lockTaken)
                    return string.Empty;
                snapshot = new List<string[]>(logger.Logdata);
            }
            finally
            {
                if (lockTaken)
                    System.Threading.Monitor.Exit(logger.Logdata);
            }

            int startIndex = Math.Max(0, snapshot.Count - maxEntries);
            StringBuilder sb = new StringBuilder(Math.Min(snapshot.Count, maxEntries) * 160);

            // Newest first
            for (int i = snapshot.Count - 1; i >= startIndex; i--)
            {
                string[] entry = snapshot[i];
                if (entry == null || entry.Length < 5)
                    continue;

                string time = entry[0] ?? string.Empty;
                string message = entry[1] ?? string.Empty;
                string source = entry[2] ?? string.Empty;
                string type = entry[4] ?? string.Empty;

                sb.Append("<tr>");
                sb.Append("<td>").Append(System.Net.WebUtility.HtmlEncode(time)).Append("</td>");
                sb.Append("<td>").Append(System.Net.WebUtility.HtmlEncode(type)).Append("</td>");
                sb.Append("<td>").Append(System.Net.WebUtility.HtmlEncode(source)).Append("</td>");
                sb.Append("<td style=\"text-align:left; white-space:pre-wrap;\">").Append(System.Net.WebUtility.HtmlEncode(message)).Append("</td>");
                string fullLine = $"{time} [{type}] {source}: {message}";
                string encodedForAttr = System.Net.WebUtility.HtmlEncode(fullLine).Replace("\"", "&quot;");
                sb.Append("<td class=\"narrow-col\"><button type=\"button\" class=\"copy-log-btn\" data-text=\"").Append(encodedForAttr).Append("\" title=\"Copy to clipboard\">Copy</button></td>");
                sb.Append("</tr>");
            }
            return sb.ToString();
        }

        /// <summary>
        /// Builds a simple HTML list of series that have old episodes which do not match the language filter.
        /// Reads language_warnings.txt written by the series scanner. Returns a message when the file is missing or empty.
        /// </summary>
        private static string GetLanguageWarningsHtml()
        {
            try
            {
                string warningPath = Path.Join(Global.Exepath, "language_warnings.txt");
                if (!File.Exists(warningPath))
                {
                    return "<html><body><h2>Language Warnings</h2><p>No warning file yet. The list is written after the next full series scan.</p></body></html>";
                }
                string[] lines = File.ReadAllLines(warningPath);
                bool hasContent = false;
                foreach (string line in lines)
                {
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        hasContent = true;
                        break;
                    }
                }
                if (!hasContent)
                {
                    return "<html><body><h2>Language Warnings</h2><p>No series currently have old episodes that fail the language filter.</p></body></html>";
                }
                StringBuilder sb = new StringBuilder();
                sb.Append("<html><head><title>Language Warnings</title></head><body>");
                sb.Append("<h2>Series with old episodes that do not match the language filter</h2>");
                sb.Append("<ul>");
                foreach (string line in lines)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    sb.Append("<li>").Append(System.Net.WebUtility.HtmlEncode(line.Trim())).Append("</li>");
                }
                sb.Append("</ul>");
                sb.Append("<p><a href=\"/\">Back to settings</a></p>");
                sb.Append("</body></html>");
                return sb.ToString();
            }
            catch (Exception ex)
            {
                Global.TaskAdmin.Logger.EX_Log($"Failed to read language warnings: {ex.Message}", "GetLanguageWarningsHtml");
                return "<html><body><h2>Language Warnings</h2><p>Error reading the warning file.</p></body></html>";
            }
        }


        /// <summary>
        /// Accepts a manual episode download request (magnet link or uploaded .torrent file)
        /// and queues it for download and later transcoding.
        /// </summary>
        /// <remarks>
        /// How it works: creates {series} {episode:00}.temp, writes state.Downloading, stores the
        /// magnet or torrent file, then calls Program.QueueManualResumeAsync so the torrent starts immediately.
        /// </remarks>
        private async Task HandleManualDownloadAsync(HttpListenerRequest req, HttpListenerResponse resp)
        {
            string seriesName = string.Empty;
            string path = string.Empty;
            int episodeNumber = 0;
            string magnet = string.Empty;
            byte[]? torrentBytes = null;

            try
            {
                string contentType = req.ContentType ?? string.Empty;
                if (!contentType.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
                {
                    resp.StatusCode = 400;
                    byte[] err = Encoding.UTF8.GetBytes("Expected multipart/form-data");
                    await resp.OutputStream.WriteAsync(err);
                    resp.Close();
                    return;
                }

                string boundary = string.Empty;
                foreach (string part in contentType.Split(';'))
                {
                    string trimmed = part.Trim();
                    if (trimmed.StartsWith("boundary=", StringComparison.OrdinalIgnoreCase))
                    {
                        boundary = trimmed.Substring("boundary=".Length).Trim('"');
                        break;
                    }
                }
                if (string.IsNullOrWhiteSpace(boundary))
                {
                    resp.StatusCode = 400;
                    resp.Close();
                    return;
                }

                using MemoryStream bodyStream = new();
                await req.InputStream.CopyToAsync(bodyStream);
                byte[] bodyBytes = bodyStream.ToArray();

                byte[] boundaryBytes = Encoding.UTF8.GetBytes("--" + boundary);
                int pos = 0;
                while (pos < bodyBytes.Length)
                {
                    int boundPos = IndexOf(bodyBytes, boundaryBytes, pos);
                    if (boundPos < 0) break;
                    int nextBound = IndexOf(bodyBytes, boundaryBytes, boundPos + boundaryBytes.Length);
                    if (nextBound < 0) nextBound = bodyBytes.Length;

                    int headerStart = boundPos + boundaryBytes.Length;
                    // skip CRLF after boundary
                    if (headerStart + 1 < bodyBytes.Length && bodyBytes[headerStart] == '\r') headerStart += 2;
                    else if (headerStart < bodyBytes.Length && bodyBytes[headerStart] == '\n') headerStart += 1;

                    int headerEnd = IndexOf(bodyBytes, Encoding.UTF8.GetBytes("\r\n\r\n"), headerStart);
                    if (headerEnd < 0) headerEnd = IndexOf(bodyBytes, Encoding.UTF8.GetBytes("\n\n"), headerStart);
                    if (headerEnd < 0) { pos = nextBound; continue; }

                    string headers = Encoding.UTF8.GetString(bodyBytes, headerStart, headerEnd - headerStart);
                    int dataStart = headerEnd + (bodyBytes[headerEnd] == '\r' ? 4 : 2);
                    int dataEnd = nextBound;
                    // trim trailing CRLF
                    if (dataEnd > dataStart + 1 && bodyBytes[dataEnd - 2] == '\r' && bodyBytes[dataEnd - 1] == '\n')
                        dataEnd -= 2;
                    else if (dataEnd > dataStart && bodyBytes[dataEnd - 1] == '\n')
                        dataEnd -= 1;

                    string name = string.Empty;
                    string filename = string.Empty;
                    foreach (string line in headers.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
                    {
                        if (line.StartsWith("Content-Disposition:", StringComparison.OrdinalIgnoreCase))
                        {
                            foreach (string dispPart in line.Split(';'))
                            {
                                string d = dispPart.Trim();
                                if (d.StartsWith("name=", StringComparison.OrdinalIgnoreCase))
                                    name = d.Substring(5).Trim('"');
                                else if (d.StartsWith("filename=", StringComparison.OrdinalIgnoreCase))
                                    filename = d.Substring(9).Trim('"');
                            }
                        }
                    }

                    byte[] valueBytes = new byte[Math.Max(0, dataEnd - dataStart)];
                    if (valueBytes.Length > 0)
                        Array.Copy(bodyBytes, dataStart, valueBytes, 0, valueBytes.Length);
                    string value = Encoding.UTF8.GetString(valueBytes);

                    if (name == "seriesName") seriesName = value.Trim();
                    else if (name == "path") path = value.Trim();
                    else if (name == "episodeNumber") int.TryParse(value.Trim(), out episodeNumber);
                    else if (name == "magnet") magnet = value.Trim();
                    else if (name == "torrentFile" && !string.IsNullOrWhiteSpace(filename) && valueBytes.Length > 0)
                        torrentBytes = valueBytes;

                    pos = nextBound;
                }

                if (string.IsNullOrWhiteSpace(seriesName) || string.IsNullOrWhiteSpace(path) || episodeNumber < 1)
                {
                    resp.StatusCode = 400;
                    byte[] err = Encoding.UTF8.GetBytes("seriesName, path and a positive episodeNumber are required.");
                    await resp.OutputStream.WriteAsync(err);
                    resp.Close();
                    return;
                }

                if (string.IsNullOrWhiteSpace(magnet) && (torrentBytes == null || torrentBytes.Length == 0))
                {
                    resp.StatusCode = 400;
                    byte[] err = Encoding.UTF8.GetBytes("Provide either a magnet link or a torrent file.");
                    await resp.OutputStream.WriteAsync(err);
                    resp.Close();
                    return;
                }

                string episodeName = seriesName.Trim() + " " + episodeNumber.ToString("00");
                string tempDir = Path.Combine(path, episodeName + ".temp");
                Directory.CreateDirectory(tempDir);

                foreach (string existing in Directory.EnumerateFiles(tempDir, "state.*"))
                {
                    try { File.Delete(existing); } catch { }
                }
                File.WriteAllText(Path.Combine(tempDir, "state.Downloading"), "Downloading");

                if (!string.IsNullOrWhiteSpace(magnet))
                {
                    File.WriteAllText(Path.Combine(tempDir, episodeName + ".magnet"), magnet);
                }
                else if (torrentBytes != null)
                {
                    File.WriteAllBytes(Path.Combine(tempDir, episodeName + ".torrent"), torrentBytes);
                }

                await Program.QueueManualResumeAsync(path, tempDir);

                resp.StatusCode = 200;
                byte[] ok = Encoding.UTF8.GetBytes("Queued " + episodeName + " for download and transcode.");
                resp.ContentType = "text/plain; charset=utf-8";
                await resp.OutputStream.WriteAsync(ok);
                resp.Close();
            }
            catch (Exception ex)
            {
                Global.TaskAdmin.Logger.EX_Log($"Manual download failed: {ex.Message}", "HandleManualDownloadAsync");
                try
                {
                    resp.StatusCode = 500;
                    byte[] err = Encoding.UTF8.GetBytes("Manual download failed: " + ex.Message);
                    await resp.OutputStream.WriteAsync(err);
                    resp.Close();
                }
                catch { }
            }
        }

        private static int IndexOf(byte[] source, byte[] pattern, int start)
        {
            for (int i = start; i <= source.Length - pattern.Length; i++)
            {
                bool match = true;
                for (int j = 0; j < pattern.Length; j++)
                {
                    if (source[i + j] != pattern[j]) { match = false; break; }
                }
                if (match) return i;
            }
            return -1;
        }

    }

}

