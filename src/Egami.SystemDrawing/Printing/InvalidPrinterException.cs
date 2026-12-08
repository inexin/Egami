using System.ComponentModel;
using System.Runtime.Serialization;

namespace Egami.SystemDrawing.Printing;

/// <summary>
/// The exception for printing to a printer that is not valid: in Egami.SystemDrawing, a name that is not registered in
/// <see cref="SystemDrawingOptions.Printers"/>, or no printer at all.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-printers"/>
/// </example>
[Serializable]
public class InvalidPrinterException : SystemException
{
    /// <summary>Initializes a new instance of the <see cref="InvalidPrinterException"/> class for the printer the settings name.</summary>
    /// <param name="settings">The settings; as in System.Drawing, null throws <see cref="NullReferenceException"/>.</param>
    public InvalidPrinterException(PrinterSettings settings)
        : base(Describe(settings))
    {
    }

    /// <summary>Initializes a new instance of the <see cref="InvalidPrinterException"/> class from serialized data.</summary>
    /// <param name="info">The serialized data.</param>
    /// <param name="context">The context.</param>
    [Obsolete("This API supports obsolete formatter-based serialization. It should not be called or extended by application code.", DiagnosticId = "SYSLIB0051", UrlFormat = "https://aka.ms/dotnet-warnings/{0}")]
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected InvalidPrinterException(SerializationInfo info, StreamingContext context)
        : base(info, context)
    {
    }

    /// <summary>Writes the exception's data for serialization.</summary>
    /// <param name="info">The serialized data.</param>
    /// <param name="context">The context.</param>
    [Obsolete("This API supports obsolete formatter-based serialization. It should not be called or extended by application code.", DiagnosticId = "SYSLIB0051", UrlFormat = "https://aka.ms/dotnet-warnings/{0}")]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public override void GetObjectData(SerializationInfo info, StreamingContext context) => base.GetObjectData(info, context);

    private static string Describe(PrinterSettings settings)
    {
        string name = settings.PrinterName;
        return name.Length == 0
            ? "No printers are installed. Egami.SystemDrawing prints to page writers: register one in SystemDrawingOptions.Printers and make it the default printer, or name it in PrinterSettings.PrinterName."
            : $"Settings to access printer '{name}' are not valid. Egami.SystemDrawing prints only to page writers registered in SystemDrawingOptions.Printers: register one under this name, or name one that is registered.";
    }
}
