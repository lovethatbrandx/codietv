using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Jellyfin.Plugin.CodieCompanion.Api;
using Codie.Companion.Core.Api;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// FIX-1011 guard: Jellyfin 10.11 moved <c>Jellyfin.Data.Entities.User</c> and removed
/// <c>IUserManager.Users</c> (→ <c>GetUsers()</c>). Fakes compile against the same 10.10 refs
/// and cannot simulate that mismatch — this test inspects the COMPILED plugin assembly's
/// metadata instead. Any compile-time bind to the moved type or the removed member
/// re-emits a TypeRef/MemberRef (measured: even a plain <c>e.Users</c> assignment emits both,
/// and so does calling a STABLE member whose signature merely carries the moved type — the
/// IMediaSourceManager.GetStaticMediaSources bind this test caught after the two known
/// sites were fixed), so asserting their ABSENCE pins the whole bug CLASS.
/// </summary>
public class UserTypeDriftGuardTests
{
    [Fact]
    public void PluginAssembly_NeverBindsTheMovedUserTypeOrTheRemovedUsersMember()
    {
        string path = typeof(CodieApiController).Assembly.Location;
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        MetadataReader md = pe.GetMetadataReader();

        // The 10.10 entity, moved to Jellyfin.Database.Implementations in 10.11.8. A single
        // signature mention (local, cast, property access) emits this TypeRef — and a
        // method containing it fails its JIT with TypeLoadException on 10.11.x.
        var movedTypeRefs = new List<string>();
        foreach (TypeReferenceHandle handle in md.TypeReferences)
        {
            TypeReference typeRef = md.GetTypeReference(handle);
            string ns = md.GetString(typeRef.Namespace);
            string name = md.GetString(typeRef.Name);
            if (name == "User" && ns == "Jellyfin.Data.Entities")
            {
                movedTypeRefs.Add($"{ns}.{name}");
            }
        }

        Assert.True(
            movedTypeRefs.Count == 0,
            "the plugin binds Jellyfin.Data.Entities.User (moved in Jellyfin 10.11.8) — route the access through a reflective probe (Api/UserInfoProbe, JellyfinMediaSourceResolver.GetStaticMediaSources)");

        // IUserManager.Users (getter get_Users), removed in 10.11.9+. Own members are
        // MethodDefs and unaffected; only foreign MemberRefs can bind the removed one.
        var removedMemberRefs = new List<string>();
        foreach (MemberReferenceHandle handle in md.MemberReferences)
        {
            MemberReference memberRef = md.GetMemberReference(handle);
            string name = md.GetString(memberRef.Name);
            if (name is "get_Users" or "GetUsers")
            {
                removedMemberRefs.Add(name);
            }
        }

        Assert.True(
            removedMemberRefs.Count == 0,
            "the plugin binds IUserManager.get_Users/GetUsers (removed in Jellyfin 10.11.9) — route the access through Api/UserInfoProbe");
    }

    [Fact]
    public void GetOptions_BuildsUsersLibrariesLanguagesInThreeSeparateLeaves()
    {
        // FIX-1011 R2 convention: each list is built in its own private leaf method so a
        // moved-member throw happens at the leaf's method load (catchable inside
        // OptionsService's try) instead of at the caller's own load (which escapes every
        // catch). This reflection check pins the convention; the fail-loud tests pin the
        // wiring. PLEX-ARCHITECTURE §2.3 moved the leaves OUT of the controller into
        // JellyfinOptionsCatalog — the isolation convention follows them.
        Assert.Equal(typeof(IActionResult), typeof(CodieApiController).GetMethod(nameof(CodieApiController.GetOptions))!.ReturnType);

        Assert.Equal(typeof(List<IdNamePair>), Leaf("BuildUsers").ReturnType);
        Assert.Equal(typeof(List<IdNamePair>), Leaf("BuildLibraries").ReturnType);
        Assert.Equal(typeof(List<CodeNamePair>), Leaf("BuildLanguages").ReturnType);
    }

    private static MethodInfo Leaf(string name)
    {
        MethodInfo? leaf = typeof(JellyfinOptionsCatalog).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.True(leaf is not null, $"options leaf '{name}' must stay a separate private method on the catalog (FIX-1011 JIT isolation)");
        return leaf!;
    }
}
