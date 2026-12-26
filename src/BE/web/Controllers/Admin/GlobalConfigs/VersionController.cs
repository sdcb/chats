using Chats.BE.Controllers.Admin.Common;
using Chats.BE.Controllers.Admin.GlobalConfigs.Dtos;
using Microsoft.AspNetCore.Mvc;
using System.Globalization;
using System.Reflection;

namespace Chats.BE.Controllers.Admin.GlobalConfigs;

[AuthorizeAdmin, Route("api/version")]
public class VersionController(ILogger<VersionController> logger) : ControllerBase
{
    static string? CurrentVersion => NormalizeCurrentVersion(
        typeof(VersionController).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(VersionController).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version);

    [HttpGet]
    public ActionResult<string> GetCurrentVersion()
    {
        return Ok(CurrentVersion);
    }

    [HttpPost("check-update")]
    public async Task<ActionResult<CheckUpdateResponse>> CheckUpdate(
        [FromServices] GitHubReleaseChecker gitHubReleaseChecker,
        CancellationToken cancellationToken)
    {
        string? tagName = null;
        try
        {
            tagName = await gitHubReleaseChecker.GetLatestReleaseTagNameAsync(cancellationToken);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Failed to get latest release tag name from GitHub.");
        }

        bool hasNewVersion = IsNewVersionAvailable(tagName, CurrentVersion);
        return Ok(new CheckUpdateResponse
        {
            CurrentVersion = CurrentVersion,
            LatestVersion = tagName,
            HasNewVersion = hasNewVersion,
        });
    }

    internal static string? NormalizeCurrentVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        string normalized = version.Trim();
        int metadataIndex = normalized.IndexOf('+');
        if (metadataIndex >= 0)
        {
            normalized = normalized[..metadataIndex];
        }

        if (normalized.StartsWith('v') || normalized.StartsWith('V'))
        {
            normalized = normalized[1..];
        }

        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }

    internal static bool TryIsNewVersionAvailable(string? latestTagName, string? currentVersion, out bool hasNewVersion)
    {
        hasNewVersion = false;
        if (string.IsNullOrWhiteSpace(latestTagName) || string.IsNullOrWhiteSpace(currentVersion))
        {
            return false;
        }

        if (!TryParseSemanticVersion(latestTagName, out SemanticVersion latest)
            || !TryParseSemanticVersion(currentVersion, out SemanticVersion current))
        {
            return false;
        }

        hasNewVersion = latest.CompareTo(current) > 0;
        return true;
    }

    internal static bool TryParseSemanticVersion(string? value, out SemanticVersion version)
    {
        version = default;

        string normalized = NormalizeCurrentVersion(value) ?? string.Empty;
        if (string.IsNullOrEmpty(normalized))
        {
            return false;
        }

        string core = normalized;
        string[] prereleaseParts = [];
        int prereleaseSeparator = normalized.IndexOf('-');
        if (prereleaseSeparator >= 0)
        {
            core = normalized[..prereleaseSeparator];
            string prerelease = normalized[(prereleaseSeparator + 1)..];
            if (string.IsNullOrEmpty(prerelease))
            {
                return false;
            }

            prereleaseParts = prerelease.Split('.');
            if (prereleaseParts.Any(part => part.Length == 0
                || !part.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-')))
            {
                return false;
            }
        }

        string[] coreParts = core.Split('.');
        if (coreParts.Length is < 3 or > 4)
        {
            return false;
        }

        int[] numericParts = new int[4];
        for (int i = 0; i < coreParts.Length; i++)
        {
            if (coreParts[i].Length == 0
                || !int.TryParse(coreParts[i], NumberStyles.None, CultureInfo.InvariantCulture, out int part)
                || part < 0)
            {
                return false;
            }

            numericParts[i] = part;
        }

        version = new SemanticVersion(numericParts, prereleaseParts);
        return true;
    }

    bool IsNewVersionAvailable(string? latestTagName, string? currentVersion)
    {
        if (string.IsNullOrWhiteSpace(latestTagName) || string.IsNullOrWhiteSpace(currentVersion))
        {
            return false;
        }

        if (!TryIsNewVersionAvailable(latestTagName, currentVersion, out bool hasNewVersion))
        {
            logger.LogWarning("Failed to parse version strings: {LatestTagName}, {CurrentVersion}", latestTagName, currentVersion);
            return false;
        }

        return hasNewVersion;
    }

    internal readonly struct SemanticVersion : IComparable<SemanticVersion>
    {
        private readonly int[] _numericParts;
        private readonly string[] _prereleaseParts;

        public SemanticVersion(int[] numericParts, string[] prereleaseParts)
        {
            _numericParts = numericParts;
            _prereleaseParts = prereleaseParts;
        }

        public int CompareTo(SemanticVersion other)
        {
            for (int i = 0; i < 4; i++)
            {
                int compare = _numericParts[i].CompareTo(other._numericParts[i]);
                if (compare != 0)
                {
                    return compare;
                }
            }

            if (_prereleaseParts.Length == 0 || other._prereleaseParts.Length == 0)
            {
                return other._prereleaseParts.Length.CompareTo(_prereleaseParts.Length);
            }

            int count = Math.Max(_prereleaseParts.Length, other._prereleaseParts.Length);
            for (int i = 0; i < count; i++)
            {
                bool hasLeft = i < _prereleaseParts.Length;
                bool hasRight = i < other._prereleaseParts.Length;
                if (!hasLeft)
                {
                    return -1;
                }
                if (!hasRight)
                {
                    return 1;
                }

                string left = _prereleaseParts[i];
                string right = other._prereleaseParts[i];
                bool leftNumeric = left.All(char.IsAsciiDigit);
                bool rightNumeric = right.All(char.IsAsciiDigit);

                int compare;
                if (leftNumeric && rightNumeric)
                {
                    if (long.TryParse(left, NumberStyles.None, CultureInfo.InvariantCulture, out long leftNumber)
                        && long.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out long rightNumber))
                    {
                        compare = leftNumber.CompareTo(rightNumber);
                    }
                    else
                    {
                        compare = string.CompareOrdinal(left, right);
                    }
                }
                else if (leftNumeric)
                {
                    compare = -1;
                }
                else if (rightNumeric)
                {
                    compare = 1;
                }
                else
                {
                    compare = string.CompareOrdinal(left, right);
                }

                if (compare != 0)
                {
                    return compare;
                }
            }

            return 0;
        }
    }
}
