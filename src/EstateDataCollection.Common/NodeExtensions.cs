namespace EstateDataCollection.Common;

public static class NodeExtensions
{
    public static Node<TEnum> ToNode<TEnum>(this TEnum enumValue) where TEnum : struct, Enum
    {
        return new Node<TEnum>(enumValue, Enum.GetName(enumValue) ?? enumValue.ToString());
    }
}