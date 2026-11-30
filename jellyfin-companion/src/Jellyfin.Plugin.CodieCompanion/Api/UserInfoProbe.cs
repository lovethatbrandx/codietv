using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;

namespace Jellyfin.Plugin.CodieCompanion.Api
{
    /// <summary>
    /// FIX-1011: anti-corruption probe for Jellyfin's drifting user model. The plugin is
    /// compiled against Jellyfin 10.10.0, where the user entity is
    /// <c>Jellyfin.Data.Entities.User</c> and <c>IUserManager.Users</c> exposes it; Jellyfin
    /// 10.11.8 moved the entity to <c>Jellyfin.Database.Implementations.Entities.User</c> and
    /// 10.11.9+ removed <c>IUserManager.Users</c> (→ <c>GetUsers()</c>). A single compile-time
    /// mention of the moved type or the removed member breaks the whole containing method at
    /// its JIT (TypeLoadException / MissingMethodException), so NOTHING here binds either:
    /// every member is resolved by NAME via reflection on the runtime type and every value
    /// travels as <c>object</c>/<c>string</c>. One binary spans 10.10 / 10.11.8 / 10.11.9+.
    /// The Id/Username property probes and the users-source members are cached per runtime
    /// type in static readonly dictionaries (probe cost is paid once per type, not per tick).
    /// </summary>
    internal static class UserInfoProbe
    {
        private static readonly ConcurrentDictionary<Type, (PropertyInfo? Id, PropertyInfo? Username)> UserProps = new();

        private static readonly ConcurrentDictionary<Type, (MethodInfo? GetUsers, PropertyInfo? Users)> UserSourceMembers = new();

        /// <summary>
        /// Reads (id, username) from a user-ish instance. The id string is the ONE canonical
        /// format (see <see cref="CanonicalId"/>): GetOptions' EnabledUsers ids and
        /// PlaybackObserver's captured session ids both flow through this method, so
        /// WatchFilter's ordinal Contains can never miss on a format mismatch (the owner's
        /// shared-server "never react to the friend" gate depends on it).
        /// </summary>
        public static (string Id, string? Username) ReadIdUsername(object user)
        {
            ArgumentNullException.ThrowIfNull(user);
            (PropertyInfo? id, PropertyInfo? username) = UserProps.GetOrAdd(user.GetType(), ResolveUserProps);
            return (CanonicalId(id?.GetValue(user)), username?.GetValue(user) as string);
        }

        /// <summary>
        /// Enumerates the users of an <c>IUserManager</c>-shaped instance:
        /// <c>GetUsers()</c> (Jellyfin 10.11.9+) first, the <c>Users</c> property
        /// (10.10 / 10.11.8) as fallback. Fails loud when neither member yields a sequence —
        /// a silent empty list would render blank dropdowns and mislead the config UI.
        /// </summary>
        public static List<(string Id, string? Username)> EnumerateUsers(object userManager)
        {
            ArgumentNullException.ThrowIfNull(userManager);
            IEnumerable userObjects = ReadUserObjects(userManager)
                ?? throw new InvalidOperationException(
                    $"user source {userManager.GetType().Name} exposes no readable GetUsers()/Users sequence");
            var users = new List<(string Id, string? Username)>();
            foreach (object? user in userObjects)
            {
                if (user is not null)
                {
                    users.Add(ReadIdUsername(user));
                }
            }

            return users;
        }

        /// <summary>
        /// The event-args side of the probe: the first of <c>e.Users</c>, boxed as
        /// <c>object</c> (never indexed as the moved element type). Unlike
        /// <see cref="EnumerateUsers"/> this degrades to null instead of throwing: a capture
        /// with no readable user source gets an empty user id, which every EnabledUsers gate
        /// rejects (empty selection = NONE too since the owner-ratified FIX-1011 bounce) —
        /// the per-user filter stays fail-closed while playback handling itself never breaks
        /// the host pipeline (NFR).
        /// </summary>
        public static object? FirstUser(object userSource)
        {
            ArgumentNullException.ThrowIfNull(userSource);
            if (ReadUserObjects(userSource) is not IEnumerable userObjects)
            {
                return null;
            }

            foreach (object? user in userObjects)
            {
                return user;
            }

            return null;
        }

        /// <summary>
        /// ONE canonical id format for everything the user gate compares: Guid → the "D"
        /// default (dashed), strings pass through unchanged. Both producers of user ids
        /// (GetOptions' list and PlaybackObserver's capture) must call this — never
        /// re-format at a call site.
        /// </summary>
        private static string CanonicalId(object? idValue) => idValue switch
        {
            null => string.Empty,
            Guid guid => guid.ToString(),
            _ => idValue.ToString() ?? string.Empty,
        };

        /// <summary>The users sequence of a source, or null when the source shape yields none.</summary>
        private static IEnumerable? ReadUserObjects(object source)
        {
            (MethodInfo? getUsers, PropertyInfo? users) = UserSourceMembers.GetOrAdd(source.GetType(), ResolveUserSourceMembers);
            if (getUsers is not null)
            {
                return getUsers.Invoke(source, null) as IEnumerable;
            }

            return users?.GetValue(source) as IEnumerable;
        }

        private static (PropertyInfo? Id, PropertyInfo? Username) ResolveUserProps(Type type)
            => (FindProperty(type, "Id"), FindProperty(type, "Username"));

        private static (MethodInfo? GetUsers, PropertyInfo? Users) ResolveUserSourceMembers(Type type)
            => (FindMethod(type, "GetUsers"), FindProperty(type, "Users"));

        /// <summary>Member lookup on the type and its interfaces (explicit implementations).</summary>
        private static T? FindMember<T>(Type type, Func<Type, T?> lookup)
            where T : MemberInfo
        {
            T? member = lookup(type);
            if (member is not null)
            {
                return member;
            }

            foreach (Type contract in type.GetInterfaces())
            {
                member = lookup(contract);
                if (member is not null)
                {
                    return member;
                }
            }

            return null;
        }

        private static PropertyInfo? FindProperty(Type type, string name)
            => FindMember<PropertyInfo>(type, t => t.GetProperty(name, BindingFlags.Public | BindingFlags.Instance));

        private static MethodInfo? FindMethod(Type type, string name)
            => FindMember<MethodInfo>(type, t => t.GetMethod(name, BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null));
    }
}
