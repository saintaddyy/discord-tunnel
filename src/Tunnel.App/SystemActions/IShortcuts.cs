namespace Tunnel.App.SystemActions;

/// <summary>All-users Start-menu shortcuts (<c>%ProgramData%\Microsoft\Windows\Start Menu\Programs</c>).</summary>
public interface IShortcuts
{
    void CreateAllUsers(string name, string target);

    void RemoveAllUsers(string name);
}
