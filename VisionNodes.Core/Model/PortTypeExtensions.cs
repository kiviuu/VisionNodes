namespace VisionNodes.Core.Model;

/// <summary>
/// Compatibility rules between port types ("can an output of type X feed an input of type Y?").
/// </summary>
public static class PortTypeExtensions
{
    /// <summary>
    /// Returns true when data of type <paramref name="source"/> can be connected
    /// to an input that expects <paramref name="target"/>.
    /// </summary>
    /// <remarks>
    /// The image types form an "is-a" hierarchy, like class inheritance:
    /// <code>
    /// BinaryMask  is-a  GrayImage  is-a  Image
    /// </code>
    /// A more specific type may go where a more general one is expected (a mask can be
    /// blurred like any image), but never the other way round: an arbitrary gray image
    /// is NOT a valid mask, it has to go through a threshold node first.
    /// This is the same rule as passing a derived class where a base class is expected
    /// (Liskov substitution principle).
    /// Labels and Number are separate worlds and only connect to themselves.
    /// </remarks>
    public static bool CanConnectTo(this PortType source, PortType target) => (source, target) switch
    {
        // Tuple pattern: one readable table instead of nested if/else.
        _ when source == target => true,
        (PortType.GrayImage, PortType.Image) => true,
        (PortType.BinaryMask, PortType.Image) => true,
        (PortType.BinaryMask, PortType.GrayImage) => true,
        _ => false
    };
}
