// The synthetic cursor can remain above CJB's search box after UIKit ends
// editing. Ignore only repeat focus of that box in that same menu instance.
internal sealed class ModSearchFocus
{
    private object? menu, field;

    public void Finish(object owner, object search)
    {
        menu = owner;
        field = search;
    }

    public bool Suppress(object? owner, object? subscriber, bool hardware)
    {
        if (menu == null) return false;
        if (hardware || !ReferenceEquals(owner,menu) || (subscriber != null && !ReferenceEquals(subscriber,field)))
        {
            menu = field = null;
            return false;
        }
        return subscriber != null;
    }

    public void Tap(object? owner)
    {
        if (ReferenceEquals(owner,menu)) menu = field = null;
    }
}
