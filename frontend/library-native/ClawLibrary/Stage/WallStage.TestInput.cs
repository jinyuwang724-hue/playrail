using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    /// <summary>自测输入（LibraryWindow 收到 wp 100+ 的注册消息）：0–3 上下左右、4 A、5 B。</summary>
    internal void TestInput(string code, nint lp = 0)
    {
        switch (code)
        {
            case "0": Move(Direction.Up); break;
            case "1": Move(Direction.Down); break;
            case "2": Move(Direction.Left); break;
            case "3": Move(Direction.Right); break;
            case "4": Activate(); break;
            case "5": Back(); break;
        }
        Log.Info($"test input {code}");
    }
}
