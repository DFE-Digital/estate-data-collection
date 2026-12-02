namespace EstateDataCollection.Common.Extensions;

public static class DictionaryExtensions
{
    public static void Add<TKey, TValue>(this Dictionary<TKey, TValue> dictionary, KeyValuePair<TKey, TValue> row)
        where TKey : notnull
    {
        dictionary[row.Key] = row.Value;
    }
}