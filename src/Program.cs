using System;

namespace Reusual
{
    /// <summary>自己写入口而不用 WPF 生成的 Main：后者返回 void，命令行模式需要可靠的进程退出码。</summary>
    public static class Program
    {
        [STAThread]
        public static int Main()
        {
            var app = new App();
            app.InitializeComponent();
            return app.Run();
        }
    }
}
