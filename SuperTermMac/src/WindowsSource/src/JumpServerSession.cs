using System;
using System.Collections.Generic;
using System.Net;
using System.Text.RegularExpressions;

namespace SuperTerm
{
    internal sealed class JumpServerTarget
    {
        public readonly string Hostname;
        public readonly string Account;

        public JumpServerTarget(string hostname, string account)
        {
            Hostname = hostname;
            Account = account;
        }
    }

    internal sealed class JumpServerSession
    {
        private static readonly Regex Escape = new Regex(
            @"\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)|\x1b\[[0-?]*[ -/]*[@-~]", RegexOptions.Compiled);
        private static readonly Regex SshTitle = new Regex(
            @"\x1b\]2;ssh://[^@\r\n]*@(?<address>[^\x07\x1b\r\n]+)(?:\x07|\x1b\\)", RegexOptions.Compiled);
        private static readonly Regex Connect = new Regex(
            @"^(?:开始连接到 |Connecting to |复用SSH连接[（(]|Reuse SSH connections \()(?<account>[^@\r\n]+)@(?<address>[^\s）)]+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex AssetHeader = new Regex(
            @"^\s*\|?\s*ID\s*\|\s*(?:Hostname|主机名)\s*(?:\||$)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex AssetRow = new Regex(
            @"^\s*\|?\s*(?<number>[0-9]+)\s*\|\s*(?<name>[^|]+)(?:\||$)", RegexOptions.Compiled);
        private static readonly Regex Hostname = new Regex(@"^[\p{L}\p{N}_][\p{L}\p{N}_.~-]{0,252}$", RegexOptions.Compiled);
        private static readonly Regex ShellHost = new Regex(
            @"^(?:\[[^\]]*\]\s*)?(?:\[[^\]@\s]+|[^@\s]+)@(?<host>[\p{L}\p{N}_.~-]+)(?=[:\s\]])[^\r\n]*[$#]\s*$",
            RegexOptions.Compiled);

        private readonly Dictionary<string, string> assets = new Dictionary<string, string>();
        private string tail = "", selectedHost, account, address;
        private bool knownGateway, atMenu, readingAssets, connecting;
        private bool idAssetPrompt;
        public bool IsGateway { get { return knownGateway; } }
        public bool HasSshTarget { get; private set; }
        public JumpServerTarget Target { get; private set; }

        public bool Observe(string output)
        {
            bool atGatewayMenu = false;
            var lines = (tail + output).Split(new[] { '\r', '\n' });
            for (int index = 0; index < lines.Length; index++)
            {
                string raw = lines[index];
                string line = Escape.Replace(raw, "").Trim();
                if (line.IndexOf("JumpServer", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    (line.IndexOf("堡垒机", StringComparison.Ordinal) >= 0 ||
                    line.IndexOf("fortress system", StringComparison.OrdinalIgnoreCase) >= 0))
                    knownGateway = true;

                // The interactive prompts and successful SSH title can arrive without a line ending.
                if ((line == "Opt>" && (knownGateway || !HasSshTarget)) || (line == "ID>" && idAssetPrompt))
                {
                    knownGateway = atMenu = atGatewayMenu = true;
                    ClearTarget();
                }
                else if ((atMenu || (knownGateway && !connecting && !HasSshTarget)) &&
                    (line.StartsWith("Opt> ", StringComparison.Ordinal) || (idAssetPrompt && line.StartsWith("ID> ", StringComparison.Ordinal))) &&
                    index < lines.Length - 1)
                {
                    atMenu = true;
                    string selection = line.Substring(5).Trim();
                    if (line.StartsWith("ID>", StringComparison.Ordinal)) selection = line.Substring(4).Trim();
                    string hostname;
                    selectedHost = assets.TryGetValue(selection, out hostname) ? hostname : ValidHostname(selection);
                    idAssetPrompt = false;
                }

                if ((atMenu || (knownGateway && !HasSshTarget)) && AssetHeader.IsMatch(line))
                {
                    assets.Clear();
                    atMenu = idAssetPrompt = readingAssets = true;
                }
                else if (readingAssets)
                {
                    var row = AssetRow.Match(line);
                    if (row.Success && assets.Count < 10000)
                        assets[row.Groups["number"].Value] = ValidHostname(row.Groups["name"].Value.Trim());
                    else if (line.StartsWith("Opt>", StringComparison.Ordinal) || line.StartsWith("ID>", StringComparison.Ordinal))
                        readingAssets = false;
                }

                if (knownGateway && (atMenu || connecting))
                {
                    var start = Connect.Match(line);
                    if (start.Success)
                    {
                        atMenu = false;
                        idAssetPrompt = false;
                        connecting = true;
                        address = start.Groups["address"].Value;
                        account = start.Groups["account"].Value.Trim();
                    }
                    var title = SshTitle.Match(raw);
                    if (connecting && title.Success &&
                        String.Equals(address, title.Groups["address"].Value, StringComparison.OrdinalIgnoreCase))
                    {
                        connecting = false;
                        HasSshTarget = true;
                        SetTarget(selectedHost ?? ValidHostname(address));
                    }
                }
                if (HasSshTarget && Target == null)
                {
                    var prompt = ShellHost.Match(line);
                    if (prompt.Success) SetTarget(ValidHostname(prompt.Groups["host"].Value));
                }
            }
            tail = lines[lines.Length - 1];
            if (tail.Length > 4096) tail = tail.Substring(tail.Length - 4096);
            return atGatewayMenu;
        }

        private void ClearTarget()
        {
            connecting = HasSshTarget = false;
            Target = null;
            selectedHost = account = address = null;
        }

        private void SetTarget(string hostname)
        {
            if (hostname != null && !String.IsNullOrWhiteSpace(account))
                Target = new JumpServerTarget(hostname, account);
        }

        private static string ValidHostname(string value)
        {
            IPAddress ip;
            return Hostname.IsMatch(value) && !value.Contains("...") && !IPAddress.TryParse(value, out ip) ? value : null;
        }
    }
}
