namespace EventsCommon.Models;

/// <summary>The sessions of one room, as shown in the agenda and on the totem.</summary>
public sealed record AgendaRoom(string Name, IReadOnlyList<Session> Sessions)
{
    /// <summary>
    /// Groups the sessions by room. Service sessions without a room (registration, coffee break...) apply to
    /// the whole venue, so they are repeated in every room.
    /// </summary>
    public static IReadOnlyList<AgendaRoom> Build(IReadOnlyCollection<Session> sessions)
    {
        var shared = sessions.Where(IsShared).ToArray();
        var rooms = sessions
            .Where(session => !IsShared(session))
            .GroupBy(session => string.IsNullOrWhiteSpace(session.Room) ? "Aula da definire" : session.Room)
            .OrderBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(group => new AgendaRoom(group.Key, Sort(group.Concat(shared))))
            .ToList();
        if (rooms.Count == 0 && shared.Length > 0)
        {
            rooms.Add(new AgendaRoom("Programma", Sort(shared)));
        }

        return rooms;
    }

    private static bool IsShared(Session session) => session.IsServiceSession && string.IsNullOrWhiteSpace(session.Room);

    private static Session[] Sort(IEnumerable<Session> sessions) => sessions.OrderBy(session => session.StartsAt).ToArray();
}
