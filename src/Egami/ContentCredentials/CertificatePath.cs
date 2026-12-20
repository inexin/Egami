namespace Egami.ContentCredentials;

/// <summary>A trust anchor configuration as path building uses it.</summary>
internal readonly record struct Anchor(Certificate Certificate, DateTimeOffset? NotBefore, DateTimeOffset? NotAfter)
{
    /// <summary>Gets whether the configuration may be used for a signature or time stamp of a time (13.4).</summary>
    internal bool AppliesAt(DateTimeOffset time) => !(time < NotBefore) && !(time > NotAfter);
}

/// <summary>
/// Path building and validation (RFC 5280, 6) from an end entity certificate to a trust anchor, through the certificates a
/// signature carries. Validity periods are not judged here: the specification reports them apart from trust, see
/// <see cref="ValidAt"/>.
/// </summary>
internal static class CertificatePath
{
    private const int MaxLength = 10;

    // Signature checks one search may make, so certificates that all name each other cost little.
    private const int MaxChecks = 64;

    /// <summary>
    /// Returns the path, the end entity first and the anchor last, or <see langword="null"/> when none leads to an anchor.
    /// </summary>
    internal static List<Certificate>? Build(
        Certificate leaf, IReadOnlyList<Certificate> others, IReadOnlyList<Anchor> anchors, DateTimeOffset time)
    {
        int checks = MaxChecks;
        List<Certificate> path = [leaf];
        return Extend(path, others, [.. anchors.Where(a => a.AppliesAt(time))], ref checks) ? path : null;
    }

    /// <summary>Returns whether every certificate of a path is within its validity period at a time.</summary>
    internal static bool ValidAt(IEnumerable<Certificate> path, DateTimeOffset time) =>
        path.All(c => time >= c.NotBefore && time <= c.NotAfter);

    private static bool Extend(List<Certificate> path, IReadOnlyList<Certificate> others, List<Anchor> anchors, ref int checks)
    {
        Certificate last = path[^1];
        if (path.Count > 1 && anchors.Any(a => a.Certificate.Data.Span.SequenceEqual(last.Data.Span)))
        {
            return Constrained(path);
        }

        foreach (Anchor anchor in anchors)
        {
            if (Issued(anchor.Certificate, last, ref checks))
            {
                path.Add(anchor.Certificate);
                if (Constrained(path))
                {
                    return true;
                }

                path.RemoveAt(path.Count - 1);
            }
        }

        if (path.Count >= MaxLength)
        {
            return false;
        }

        foreach (Certificate issuer in others)
        {
            if (path.Any(c => c.Data.Span.SequenceEqual(issuer.Data.Span))
                || CertificateProfile.CheckAuthority(issuer) is not null || !Issued(issuer, last, ref checks))
            {
                continue;
            }

            path.Add(issuer);
            if (Extend(path, others, anchors, ref checks))
            {
                return true;
            }

            path.RemoveAt(path.Count - 1);
        }

        return false;
    }

    private static bool Issued(Certificate issuer, Certificate subject, ref int checks) =>
        Certificate.SameName(issuer.SubjectData, subject.IssuerData)
        && checks-- > 0
        && SignatureAlgorithms.Verify(issuer, subject.SignatureAlgorithm, subject.ToBeSigned.Span, subject.Signature.Span);

    // Path length, name and policy constraints of every authority above the end entity (6.1.3 and 6.1.4).
    private static bool Constrained(List<Certificate> path)
    {
        bool policies = true;
        for (int i = path.Count - 1; i > 0; i--)
        {
            Certificate authority = path[i];
            int below = 0;
            for (int j = i - 1; j > 0; j--)
            {
                below += path[j].IsSelfIssued ? 0 : 1;
            }

            if (authority.PathLength < below)
            {
                return false;
            }

            for (int j = i - 1; authority.Constraints is not null && j >= 0; j--)
            {
                // A self-issued intermediate is exempt; the end entity never is.
                if ((j == 0 || !path[j].IsSelfIssued) && !authority.Constraints.Allows(path[j]))
                {
                    return false;
                }
            }

            // No certificate policy is asked for, so only a demand for an explicit one can fail: it then needs policies
            // all the way down.
            if (authority.RequiresExplicitPolicy)
            {
                for (int j = i - 1; j >= 0; j--)
                {
                    policies &= path[j].HasPolicies;
                }
            }
        }

        return policies;
    }
}
