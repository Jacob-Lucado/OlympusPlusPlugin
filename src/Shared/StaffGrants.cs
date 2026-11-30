using Dapper;
using OlympusPlus.Database;
using Plus.Database;
using Plus.HabboHotel.Permissions;

namespace OlympusPlus.Shared;

/// <summary>
/// The editors check keys that PlusEMU gives no role by default. While no role holds a key, it is given to every role
/// that can manage roles, so the hotel owner can open the editor; a key taken away from every role is given back.
/// </summary>
public sealed class StaffGrants(IDatabase database, IAccessControl access)
{
    private static readonly string[] EditorKeys = [OlympusPermissions.BattlePassManage, OlympusPermissions.FortuneWheelManage, PermissionKeys.CommandUpdateBadgeDefinitions];

    public void Apply()
    {
        using var connection = database.Connection();
        var added = 0;

        foreach (var key in EditorKeys) {
            added += connection.Execute(
                """
                INSERT IGNORE INTO role_permissions (role_id, permission_key)
                SELECT role_id, @key FROM role_permissions WHERE permission_key = 'housekeeping.roles.manage'
                AND NOT EXISTS (SELECT 1 FROM (SELECT 1 FROM role_permissions WHERE permission_key = @key) held)
                """,
                new { key });
        }

        if (added > 0) {
            access.Reload();
        }
    }
}
