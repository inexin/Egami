using System.Security;
using System.Security.Permissions;

namespace Egami.SystemDrawing.Printing;

#pragma warning disable SYSLIB0003 // Code access security is obsolete, and so are these, as in .NET.

/// <summary>
/// Code access security for printing, which .NET no longer enforces: kept so code that names it compiles, it never denies
/// anything. It implements <see cref="IPermission"/> itself, as .NET's CodeAccessPermission lives in a package Egami does not take.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing"/>
/// </example>
[Obsolete("Code Access Security is not supported or honored by the runtime.", DiagnosticId = "SYSLIB0003", UrlFormat = "https://aka.ms/dotnet-warnings/{0}")]
public sealed class PrintingPermission : IPermission
{
    /// <summary>Initializes a new instance of the <see cref="PrintingPermission"/> class.</summary>
    /// <param name="state">The state; ignored.</param>
    public PrintingPermission(PermissionState state)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="PrintingPermission"/> class.</summary>
    /// <param name="printingLevel">The level; kept, never enforced.</param>
    public PrintingPermission(PrintingPermissionLevel printingLevel)
    {
        Level = printingLevel;
    }

    /// <summary>Gets or sets the printing level; never enforced.</summary>
    public PrintingPermissionLevel Level { get; set; }

    /// <summary>Returns a copy.</summary>
    /// <returns>The copy.</returns>
    public IPermission Copy() => new PrintingPermission(Level);

    /// <summary>Does nothing.</summary>
    /// <param name="elem">The XML; ignored.</param>
    public void FromXml(SecurityElement elem)
    {
    }

    /// <summary>Returns null, as .NET's permissions do.</summary>
    /// <param name="target">The other permission; ignored.</param>
    /// <returns>Null.</returns>
    public IPermission? Intersect(IPermission? target) => null;

    /// <summary>Returns false, as .NET's permissions do.</summary>
    /// <param name="target">The other permission; ignored.</param>
    /// <returns>False.</returns>
    public bool IsSubsetOf(IPermission? target) => false;

    /// <summary>Returns false, as .NET's permissions do.</summary>
    /// <returns>False.</returns>
    public bool IsUnrestricted() => false;

    /// <summary>Does nothing: the demand always succeeds.</summary>
    public void Demand()
    {
    }

    /// <summary>Returns null, as .NET's permissions do.</summary>
    /// <returns>Null.</returns>
    public SecurityElement? ToXml() => null;

    /// <summary>Returns null, as .NET's permissions do.</summary>
    /// <param name="target">The other permission; ignored.</param>
    /// <returns>Null.</returns>
    public IPermission? Union(IPermission? target) => null;
}

/// <summary>Asks for a printing permission, which .NET no longer enforces; it never denies anything.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing"/>
/// </example>
[AttributeUsage(AttributeTargets.All, AllowMultiple = true)]
[Obsolete("Code Access Security is not supported or honored by the runtime.", DiagnosticId = "SYSLIB0003", UrlFormat = "https://aka.ms/dotnet-warnings/{0}")]
public sealed class PrintingPermissionAttribute : CodeAccessSecurityAttribute
{
    /// <summary>Initializes a new instance of the <see cref="PrintingPermissionAttribute"/> class.</summary>
    /// <param name="action">The action; ignored.</param>
    public PrintingPermissionAttribute(SecurityAction action)
        : base(action)
    {
    }

    /// <summary>Gets or sets the printing level; never enforced.</summary>
    public PrintingPermissionLevel Level { get; set; }

    /// <summary>Returns null, as .NET's permission attributes do.</summary>
    /// <returns>Null.</returns>
    public override IPermission? CreatePermission() => null;
}
