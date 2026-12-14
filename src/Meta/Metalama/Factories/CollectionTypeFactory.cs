using Metalama.Framework.Aspects;
using Metalama.Framework.Code;

namespace LightningArc.Metalama;

/// <summary>
/// A compile-time type factory for creating generic instances
/// of common collections such as <see cref="IEnumerable{T}"/> and <see cref="List{T}"/>.
/// </summary>
[CompileTime]
public static class CollectionTypeFactory
{
    #region Types
    private static readonly Type _iEnumerableType = typeof(IEnumerable<>);

    private static readonly Type _listType = typeof(List<>);
    #endregion

    #region GetIEnumerableType
    /// <summary>
    /// Creates a generic instance of <see cref="IEnumerable{T}"/> with the specified element type.
    /// </summary>
    /// <param name="type">The element type (<c>T</c>) of the <see cref="IEnumerable{T}"/>.</param>
    /// <returns>An <see cref="INamedType"/> representing <c>IEnumerable&lt;type&gt;</c>.</returns>

    [CompileTime] 
    public static INamedType GetIEnumerableType(Type type) => NamedTypeFactory.GetType(_iEnumerableType).MakeGenericInstance(type);

    /// <summary>
    /// Creates a generic instance of <see cref="IEnumerable{T}"/> with the specified element type.
    /// </summary>
    /// <param name="type">The element type (<c>T</c>) of the <see cref="IEnumerable{T}"/>.</param>
    /// <returns>An <see cref="INamedType"/> representing <c>IEnumerable&lt;type&gt;</c>.</returns>

    [CompileTime] 
    public static INamedType GetIEnumerableType(IType type) => NamedTypeFactory.GetType(_iEnumerableType).MakeGenericInstance(type);
    #endregion

    #region GetListType
    /// <summary>
    /// Creates a generic instance of <see cref="List{T}"/> with the specified element type.
    /// </summary>
    /// <param name="type">The element type (<c>T</c>) of the <see cref="List{T}"/>.</param>
    /// <returns>An <see cref="INamedType"/> representing <c>List&lt;type&gt;</c>.</returns>
    [CompileTime]
    public static INamedType GetListType(Type type) => NamedTypeFactory.GetType(_listType).MakeGenericInstance(type);

    /// <summary>
    /// Creates a generic instance of <see cref="List{T}"/> with the specified element type.
    /// </summary>
    /// <param name="type">The element type (<c>T</c>) of the <see cref="List{T}"/>.</param>
    /// <returns>An <see cref="INamedType"/> representing <c>List&lt;type&gt;</c>.</returns>

    [CompileTime]
    public static INamedType GetListType(IType type) => NamedTypeFactory.GetType(_listType).MakeGenericInstance(type);
    #endregion
}

