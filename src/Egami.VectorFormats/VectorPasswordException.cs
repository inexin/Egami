namespace Egami.VectorFormats;

/// <summary>Thrown when a drawing is encrypted and no password, or not the right one, was given to load it.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="password"/>
/// </example>
public sealed class VectorPasswordException : EgamiException
{
    /// <summary>Initializes a new instance of the <see cref="VectorPasswordException"/> class.</summary>
    /// <param name="message">What is wrong, as a sentence.</param>
    /// <param name="wrongPassword"><see langword="true"/> when a password was given and it is not the right one; <see langword="false"/> when none was given.</param>
    public VectorPasswordException(string message, bool wrongPassword)
        : base(message)
    {
        WrongPassword = wrongPassword;
    }

    /// <summary>Gets a value indicating whether a password was given and it is not the right one, rather than none given.</summary>
    public bool WrongPassword { get; }
}
