// Xbox / Game Pass 游戏的成就：要用户的微软账号登录拿 Xbox Live 令牌（登录方式等 jinyu 定）。
// 没登录时 Available 为 false，菜单里不出现「成就」行。
namespace ClawLibrary.Data;

public static class XboxAchievements
{
    public static bool Available(string aumid) => false;

    public static Task<AchievementSet?> ReadAsync(string aumid) => Task.FromResult<AchievementSet?>(null);
}
