namespace Drova_Modding_API.Systems
{
    /// <summary>One filter per mod. <see cref="All"/> is an array, so asking them all allocates nothing.</summary>
    internal sealed class OwnedFilters<TFilter> where TFilter : Delegate
    {
        private readonly Dictionary<string, TFilter> _byOwner = new();

        internal TFilter[] All { get; private set; } = [];

        internal void Set(string owner, TFilter? filter)
        {
            if (filter == null) _byOwner.Remove(owner);
            else _byOwner[owner] = filter;
            All = _byOwner.Values.ToArray();
        }
    }
}
