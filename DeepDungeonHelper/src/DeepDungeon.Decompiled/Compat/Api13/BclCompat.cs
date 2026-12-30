// .NET 9 replacement for the .NET 10 BCL InlineArray9<T> helper.
// Compiled only for TW-API13 (net9.0). The [InlineArray] attribute and implicit span
// conversion are available in .NET 9; only the generated helper type is missing.
#nullable enable
using System.Runtime.CompilerServices;

namespace System.Runtime.CompilerServices;

[InlineArray(9)]
internal struct InlineArray9<T>
{
    private T _element0;
}

[InlineArray(3)]
internal struct InlineArray3<T>
{
    private T _element0;
}
