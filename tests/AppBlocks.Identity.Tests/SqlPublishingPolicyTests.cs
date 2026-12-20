using AurorisNet.AppBlocks.Authentication;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using static AurorisNet.AppBlocks.Tests.TestStubs;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>
/// Who may publish SQL, on stand-ins for the User and the node: a backoffice administrator, or, with nobody signed in, a node an
/// administrator or the super user last wrote. <c>SqlPublishingTests</c> publishes real nodes on a site.
/// </summary>
public sealed class SqlPublishingPolicyTests
{
    private const string Refused = "Only administrators.";

    [Fact]
    public void A_publish_with_no_current_user_is_judged_by_the_nodes_last_writer()
    {
        const int superUserId = -1;
        var administrator = User(Constants.Security.AdminGroupAlias);
        var editor = User("editor");
        // The super user is judged by its key, whatever groups it is in.
        var superUser = User("editor", Constants.Security.SuperUserKey);
        var users = Stub<IUserService>((method, args) => method.Name == "GetUserById"
            ? (int)args![0]! switch { superUserId => superUser, 7 => administrator, 8 => editor, _ => null } : throw new NotImplementedException(method.Name));
        var access = new ApplicationAccessPolicy(users);
        string? Refusal(IUser? current, int writer) => access.Refusal(Security(current), Node(writer), Refused);
        // A signed-in User is judged as before, whoever last wrote the node.
        Assert.Null(Refusal(administrator, 8));
        Assert.Equal(Refused, Refusal(editor, superUserId));
        // Nobody signed in, as for a scheduled release or startup work: the writer decides.
        Assert.Null(Refusal(null, superUserId));
        Assert.Null(Refusal(null, 7));
        Assert.Contains("an AppBlocks administrator must publish it", Refusal(null, 8));
        Assert.Contains("an AppBlocks administrator must publish it", Refusal(null, 99));
        Assert.Contains("an AppBlocks administrator must publish it", access.Refusal(null, Node(8), Refused));
    }

    [Fact]
    public void A_missing_access_policy_refuses_the_publish_and_names_AddAppBlocks()
    {
        // Without the policy, as when a host did not call AddAppBlocks, nobody can be checked, so even an administrator's publish is refused.
        var refusal = ((ApplicationAccessPolicy?)null).Refusal(Security(User(Constants.Security.AdminGroupAlias)), Node(-1), Refused);
        Assert.NotNull(refusal);
        Assert.Contains("not registered", refusal);
        Assert.Contains("AddAppBlocks", refusal);
        // The policy is checked before the node or the signed-in user is read.
        Assert.Equal(refusal, ((ApplicationAccessPolicy?)null).Refusal(null, null!, Refused));
    }

    private static IUser User(string group, Guid? key = null)
    {
        IReadOnlyUserGroup[] groups = [Stub<IReadOnlyUserGroup>((method, _) => method.Name == "get_Alias" ? group : throw new NotImplementedException(method.Name))];
        var id = key ?? Guid.NewGuid();
        return Stub<IUser>((method, _) => method.Name switch {
            "get_Key" => id, "get_IsApproved" => true, "get_IsLockedOut" => false, "get_Groups" => groups, _ => throw new NotImplementedException(method.Name),
        });
    }

    private static IContent Node(int writer) => Stub<IContent>((method, _) => method.Name switch {
        "get_WriterId" => writer, "get_Name" => "Orders", _ => throw new NotImplementedException(method.Name),
    });

    private static IBackOfficeSecurityAccessor Security(IUser? current)
    {
        var security = Stub<IBackOfficeSecurity>((method, _) => method.Name == "get_CurrentUser" ? current : throw new NotImplementedException(method.Name));
        return Stub<IBackOfficeSecurityAccessor>((method, _) => method.Name == "get_BackOfficeSecurity" ? security : throw new NotImplementedException(method.Name));
    }
}
