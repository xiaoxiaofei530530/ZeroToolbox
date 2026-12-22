using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AtasToolbox.Rithmic
{
    /// <summary>Archives activated accounts in the same AtasToolbox/accounts.json shape as the reference.</summary>
    public sealed class RithmicAccountStore
    {
        private readonly object _sync = new object();
        public string Directory { get; private set; }
        public string FilePath { get { return Path.Combine(Directory, "accounts.json"); } }
        public string LastError { get; private set; } = "";

        public RithmicAccountStore(string directory)
        {
            Directory = directory;
        }

        public bool TrySave(RithmicAccount account, out string error)
        {
            error = "";
            lock (_sync)
            {
                try
                {
                    System.IO.Directory.CreateDirectory(Directory);
                    string file = FilePath;
                    List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
                    if (File.Exists(file))
                    {
                        try
                        {
                            string old = File.ReadAllText(file, Encoding.UTF8);
                            using (JsonDocument doc = JsonDocument.Parse(old))
                            {
                                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                                {
                                    foreach (JsonElement e in doc.RootElement.EnumerateArray())
                                    {
                                        if (e.ValueKind != JsonValueKind.Object) continue;
                                        Dictionary<string, object> row = new Dictionary<string, object>();
                                        foreach (JsonProperty p in e.EnumerateObject())
                                            row[p.Name] = p.Value.ValueKind == JsonValueKind.String ? (object)(p.Value.GetString() ?? "") : p.Value.GetRawText();
                                        list.Add(row);
                                    }
                                }
                            }
                        }
                        catch { }
                    }
                    string existing = (account.Email ?? "").Trim().ToLowerInvariant();
                    list.RemoveAll(r => r.ContainsKey("Email") && (r["Email"]?.ToString() ?? "").Trim().ToLowerInvariant() == existing);
                    list.Insert(0, new Dictionary<string, object>
                    {
                        ["Time"] = String.IsNullOrEmpty(account.ActivatedAt) ? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") : account.ActivatedAt,
                        ["Email"] = account.Email ?? "",
                        ["Password"] = account.Password ?? "",
                        ["MailProvider"] = account.MailProvider ?? "",
                        ["Type"] = account.Trial ?? "",
                        ["Activated"] = "已激活",
                        ["Raw"] = "Rithmic " + (account.Trial ?? "")
                    });
                    File.WriteAllText(file, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                    return true;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    error = ex.Message;
                    return false;
                }
            }
        }
    }
}
