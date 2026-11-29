using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SupermarketMotionComfort
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            using (var mutex = new Mutex(true, @"Local\SupermarketMotionComfortSetup", out bool first))
            {
                if (!first)
                {
                    MessageBox.Show("舒适模式安装器已经打开。");
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new SetupForm());
            }
        }
    }

    internal sealed class SetupForm : Form
    {
        private readonly Label status = new Label();
        private readonly TextBox location = new TextBox();
        private readonly ProgressBar progress = new ProgressBar();
        private readonly Button online = new Button();
        private readonly Button offline = new Button();
        private readonly Button browse = new Button();
        private CancellationTokenSource cancellation;
        private string directory;

        public SetupForm()
        {
            Text = "Supermarket Together · 舒适模式";
            ClientSize = new Size(510, 220);
            AutoScaleMode = AutoScaleMode.Font;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 10);
            var title = new Label
            {
                Text = "舒适模式 · 安装与更新",
                AutoSize = true,
                Location = new Point(20, 18),
                Font = new Font(Font, FontStyle.Bold)
            };
            status.SetBounds(20, 52, 470, 50);
            location.SetBounds(20, 106, 350, 28);
            location.ReadOnly = true;
            location.Text = "正在识别 Steam 游戏目录…";
            browse.SetBounds(378, 104, 112, 32);
            browse.Text = "选择目录";
            progress.SetBounds(20, 146, 470, 8);
            online.SetBounds(20, 172, 220, 32);
            online.Text = "检查更新并安装";
            offline.SetBounds(250, 172, 240, 32);
            offline.Text = "离线安装 " + Product.Version;
            Controls.AddRange(new Control[] { title, status, location, browse, progress, online, offline });

            browse.Click += (_, __) => ChooseDirectory();
            online.Click += async (_, __) => await RunInstall(false);
            offline.Click += async (_, __) => await RunInstall(true);
            Shown += async (_, __) =>
            {
                try
                {
                    var games = InstallerCore.FindGames();
                    if (games.Length == 1)
                    {
                        SetDirectory(games[0]);
                        await RunInstall(false);
                    }
                    else
                    {
                        location.Clear();
                        status.Text = games.Length == 0 ? "请选择 Steam 游戏目录。" : "找到多个安装，请选择要更新的游戏目录。";
                    }
                }
                catch (Exception error) { status.Text = error.Message; }
            };
        }

        private void SetDirectory(string path)
        {
            directory = path;
            location.Text = path;
        }

        private bool ChooseDirectory()
        {
            using (var dialog = new FolderBrowserDialog
            {
                Description = "选择包含 Supermarket Together.exe 的文件夹",
                SelectedPath = directory ?? "",
                ShowNewFolderButton = false
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return false;
                if (!InstallerCore.IsGameDirectory(dialog.SelectedPath))
                {
                    status.Text = "请选择包含 Supermarket Together.exe 的文件夹。";
                    return false;
                }
                SetDirectory(dialog.SelectedPath);
                return true;
            }
        }

        private async Task RunInstall(bool local)
        {
            if (cancellation != null || (directory == null && !ChooseDirectory()))
                return;

            cancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            online.Enabled = offline.Enabled = browse.Enabled = false;
            progress.Style = ProgressBarStyle.Marquee;
            string game = directory;
            try
            {
                string version = Product.Version;
                UpdateManifest manifest = null;
                if (!local)
                {
                    status.Text = "正在检查 GitHub 上的最新版…";
                    manifest = await Task.Run(() => InstallerCore.FetchLatest(token));
                    version = manifest.version;
                }

                var installed = InstallerCore.InstalledVersion(game);
                var release = new Version(version + ".0");
                if (installed > release || (!local && installed == release && InstallerCore.HasLoader(game)))
                {
                    status.Text = "已安装 " + installed.ToString(3) + "，可以启动游戏。";
                    return;
                }

                status.Text = local ? "正在安装内置版本…" : "正在下载并校验 " + version + "…";
                byte[] package = local ? InstallerCore.EmbeddedPackage() :
                    await Task.Run(() => InstallerCore.FetchPackage(manifest, token));
                token.ThrowIfCancellationRequested();
                status.Text = "正在安装 " + version + "…";
                bool applied = await Task.Run(() => InstallerCore.Install(game, package, version, token));
                status.Text = applied ? "已安装 " + version + "。启动游戏后按 F8 开关舒适模式。" : "本机已安装更高版本。";
            }
            catch (Exception error)
            {
                status.Text = token.IsCancellationRequested ? "已取消。" :
                    error.Message + (error is System.Net.WebException ? " 连接失败时可尝试离线安装。" : "");
            }
            finally
            {
                progress.Style = ProgressBarStyle.Blocks;
                online.Enabled = offline.Enabled = browse.Enabled = true;
                cancellation.Dispose();
                cancellation = null;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (cancellation != null)
            {
                e.Cancel = true;
                cancellation.Cancel();
                status.Text = "正在取消…";
            }
            base.OnFormClosing(e);
        }
    }
}
