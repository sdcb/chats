public class RoleTests
{
    [Fact]
    public async Task AdminManagesUsersButOnlyRootCanManageOperators()
    {
        using var g = new Gateway();
        await g.Start();
        const string password = "operator-example";
        long op = g.Add("users", ("name", "Operator"), ("role", 10), ("password", password));
        long owner = g.Add("users", ("name", "Owner2"), ("role", 100));
        var session = new Session(g);
        session.Login("Operator", password);
        var me = session.Call("overview")["me"]!;
        Assert.True(me.Flag("admin"));
        Assert.Equal(10, me.Number("role"));
        session.Call("monitor");
        session.Call("diagnostics", status: 403);
        session.Call("site", Obj(), 403);
        var user = Obj(("name", "Member"), ("password", password), ("enabled", true));
        long member = session.Call("manage/users", user).Number("id");
        session.Call("manage/credit", Obj(("userId", member), ("amount", 5)));
        foreach (long target in new[] { 1L, op, owner })
        {
            session.Call("manage/users", user.With(("id", target)), 403);
            session.Call("manage/credit", Obj(("userId", target), ("amount", 5)), 403);
        }
        session.Call("manage/users", user.With(("id", member), ("role", 100)), 403);
        session.Call("manage/users", user.With(("id", member), ("admin", true)), 403);
        g.Manage("users", Obj(("id", op), ("name", "Operator"), ("role", 1)));
        session.Call("overview", status: 401);
        session.Login("Operator", password);
        Assert.Equal(1, session.Call("overview")["me"]!.Number("role"));
        session.Call("monitor", status: 403);
    }
}
