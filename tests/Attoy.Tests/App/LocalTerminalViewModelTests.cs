using System.Text;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class LocalTerminalViewModelTests
{
    [TestMethod]
    public async Task Starts_local_shell_renders_output_and_accepts_input()
    {
        var vm = new LocalTerminalViewModel();
        var markerSeen = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.RedrawRequested += () =>
        {
            var text = vm.Engine.GetScreenText();
            if (text.Contains("ATTOY_VM_42", StringComparison.Ordinal))
                markerSeen.TrySetResult(text);
        };
        await vm.StartAsync();
        var command = OperatingSystem.IsWindows()
            ? "echo ATTOY_VM_$((40+2))\r"
            : "echo ATTOY_VM_$((40+2))\n";
        await vm.SendInputAsync(Encoding.UTF8.GetBytes(command));
        var completed = await Task.WhenAny(markerSeen.Task, Task.Delay(TimeSpan.FromSeconds(8)));
        if (completed == markerSeen.Task)
        {
            var screen = await markerSeen.Task;
            StringAssert.Contains(screen, "ATTOY_VM_42");
            vm.Resize(100, 30);
            Assert.AreEqual(100, vm.Engine.Columns);
            Assert.AreEqual(30, vm.Engine.Rows);
        }
        else
        {
            Assert.Fail("local shell did not print the marker; status=" + vm.StatusText + "; screen=" + vm.Engine.GetScreenText());
        }
        vm.Close();
    }
}
