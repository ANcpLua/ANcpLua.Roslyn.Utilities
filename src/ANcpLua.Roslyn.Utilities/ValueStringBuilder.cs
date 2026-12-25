// Licensed under the MIT License.

using System.Buffers;

namespace ANcpLua.Roslyn.Utilities;

/// <summary>Pooled ref-struct string builder: starts on a caller-supplied stack buffer, rents from <see cref="ArrayPool{T}" /> on growth, returns the rental on <see cref="Dispose" />. For hot-path codegen.</summary>
#if ANCPLUA_ROSLYN_PUBLIC
public
#else
internal
#endif
    ref struct ValueStringBuilder
{
    private char[]? _arrayFromPool;
    private Span<char> _span;
    private int _pos;

    /// <summary>
    ///     Initializes a new instance of the <see cref="ValueStringBuilder" /> with an initial buffer.
    /// </summary>
    /// <param name="initialBuffer">The initial buffer used before renting from the pool.</param>
    public ValueStringBuilder(Span<char> initialBuffer)
    {
        _arrayFromPool = null;
        _span = initialBuffer;
        _pos = 0;
    }

    /// <summary>
    ///     Returns any rented buffers to the shared pool. Safe to call more than once.
    /// </summary>
    public void Dispose()
    {
        var toReturn = _arrayFromPool;
        _arrayFromPool = null;
        _span = default;
        _pos = 0;

        if (toReturn is not null)
            ArrayPool<char>.Shared.Return(toReturn);
    }

    /// <summary>
    ///     Appends a string to the builder.
    /// </summary>
    /// <param name="str">The string to append.</param>
    public void Append(string str)
    {
        if (str.Length > _span.Length - _pos)
            Grow(str.Length);

        str.AsSpan().CopyTo(_span[_pos..]);
        _pos += str.Length;
    }

    /// <summary>
    ///     Appends a span of characters to the builder.
    /// </summary>
    /// <param name="str">The span to append.</param>
    public void Append(ReadOnlySpan<char> str)
    {
        if (str.Length > _span.Length - _pos)
            Grow(str.Length);

        str.CopyTo(_span[_pos..]);
        _pos += str.Length;
    }

    /// <summary>
    ///     Appends a single character to the builder.
    /// </summary>
    /// <param name="c">The character to append.</param>
    public void Append(char c)
    {
        if (_pos >= _span.Length)
            Grow(1);

        _span[_pos++] = c;
    }

    private void Grow(int additional)
    {
        var required = (long)_pos + additional;
        if (required > int.MaxValue)
            throw new OutOfMemoryException("ValueStringBuilder exceeded maximum buffer capacity.");

        var newSize = (int)Math.Min(int.MaxValue, Math.Max((long)_span.Length * 2, required));
        var newArray = ArrayPool<char>.Shared.Rent(newSize);
        _span[.._pos].CopyTo(newArray);

        if (_arrayFromPool is not null)
            ArrayPool<char>.Shared.Return(_arrayFromPool);

        _arrayFromPool = newArray;
        _span = _arrayFromPool.AsSpan(0, newSize);
    }

    /// <summary>
    ///     Returns the current contents as a trimmed string.
    /// </summary>
    /// <returns>The trimmed string representation.</returns>
    public readonly string ToTrimString()
    {
#if NETSTANDARD2_0
        return new string(_span[.._pos].Trim().ToArray());
#else
        return new string(_span[.._pos].Trim());
#endif
    }

    /// <summary>
    ///     Returns the current contents as a string.
    /// </summary>
    /// <returns>The string representation.</returns>
    public readonly override string ToString()
    {
#if NETSTANDARD2_0
        return new string(_span[.._pos].ToArray());
#else
        return new string(_span[.._pos]);
#endif
    }
}