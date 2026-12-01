using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using SteamAuth;

namespace Steam_Desktop_Authenticator
{
    public partial class ConfirmationFormWeb : Form
    {
        private readonly SteamGuardAccount steamAccount;
        private readonly List<CheckBox> confirmationSelections = new List<CheckBox>();
        private int selectedCount;
        private bool busy;

        public ConfirmationFormWeb(SteamGuardAccount steamAccount)
        {
            InitializeComponent();
            this.steamAccount = steamAccount;
            this.Text = String.Format("Trade Confirmations - {0}", steamAccount.AccountName);
        }

        private async Task LoadData()
        {
            var list = splitContainer1.Panel2;
            list.SuspendLayout();
            try
            {
                while (list.Controls.Count > 0)
                    list.Controls[0].Dispose();

                confirmationSelections.Clear();
                selectedCount = 0;
                list.AutoScrollPosition = Point.Empty;
            }
            finally
            {
                list.ResumeLayout();
            }

            try
            {
                if (steamAccount.Session.IsRefreshTokenExpired())
                {
                    MessageBox.Show(this, "Your session has expired. Use the login again button under the selected account menu.",
                        "Trade Confirmations", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    Close();
                    return;
                }

                if (steamAccount.Session.IsAccessTokenExpired())
                {
                    try
                    {
                        await steamAccount.Session.RefreshAccessToken();
                    }
                    catch (Exception ex)
                    {
                        if (!IsDisposed)
                        {
                            MessageBox.Show(this, ex.Message, "Steam Login Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                            Close();
                        }
                        return;
                    }
                }

                if (IsDisposed)
                    return;

                // SteamAuth can synchronize the Steam clock before its first asynchronous request.
                var confirmations = await Task.Run(steamAccount.FetchConfirmationsAsync);
                if (IsDisposed)
                    return;

                if (confirmations == null || confirmations.Length == 0)
                {
                    ShowListMessage("Nothing to confirm/cancel", Color.Black);
                    return;
                }

                list.SuspendLayout();
                try
                {
                    foreach (var confirmation in confirmations)
                        list.Controls.Add(CreateConfirmationRow(confirmation));
                }
                finally
                {
                    list.ResumeLayout();
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                    ShowListMessage("Something went wrong:\n" + ex.Message, Color.Red);
            }
        }

        private Panel CreateConfirmationRow(Confirmation confirmation)
        {
            Panel panel = new Panel { Dock = DockStyle.Top, Height = 120 };
            panel.Paint += (s, e) =>
            {
                if (panel.ClientSize.Width > 0 && panel.ClientSize.Height > 0)
                {
                    using (var brush = new LinearGradientBrush(panel.ClientRectangle, Color.Black, Color.DarkCyan, 90F))
                        e.Graphics.FillRectangle(brush, panel.ClientRectangle);
                }
            };

            var selection = new CheckBox
            {
                AutoSize = true,
                BackColor = Color.Transparent,
                Location = new Point(8, 20),
                AccessibleName = "Select " + confirmation.Headline,
                Tag = confirmation
            };
            selection.CheckedChanged += (s, e) =>
            {
                selectedCount += selection.Checked ? 1 : -1;
                UpdateActionButtons();
            };
            confirmationSelections.Add(selection);
            panel.Controls.Add(selection);

            if (!string.IsNullOrEmpty(confirmation.Icon))
            {
                var pictureBox = new PictureBox
                {
                    Size = new Size(60, 60),
                    Location = new Point(30, 20),
                    SizeMode = PictureBoxSizeMode.Zoom,
                    InitialImage = null,
                    ErrorImage = null
                };
                pictureBox.Disposed += (s, e) =>
                {
                    pictureBox.CancelAsync();
                    pictureBox.Image?.Dispose();
                };
                panel.Controls.Add(pictureBox);
                // PictureBox starts the asynchronous load when the row is first painted.
                pictureBox.ImageLocation = confirmation.Icon;
            }

            panel.Controls.Add(new Label
            {
                Text = $"{confirmation.Headline}\n{confirmation.Creator}",
                AutoSize = true,
                ForeColor = Color.Snow,
                Location = new Point(100, 20),
                BackColor = Color.Transparent
            });
            panel.Controls.Add(new Label
            {
                Text = String.Join("\n", confirmation.Summary ?? Enumerable.Empty<string>()),
                AutoSize = true,
                ForeColor = Color.Snow,
                Location = new Point(100, 60),
                BackColor = Color.Transparent
            });

            return panel;
        }

        private void ShowListMessage(string text, Color color)
        {
            splitContainer1.Panel2.Controls.Add(new Label
            {
                Text = text,
                AutoSize = true,
                ForeColor = color,
                Location = new Point(20, 20)
            });
        }

        private void UpdateActionButtons()
        {
            btnSelectAll.Enabled = !busy && confirmationSelections.Count > 0;
            btnConfirm.Enabled = btnCancel.Enabled = !busy && selectedCount > 0;
            btnSelectAll.Text = selectedCount > 0 && selectedCount == confirmationSelections.Count
                ? "Deselect All"
                : "Select All";
        }

        private void btnSelectAll_Click(object sender, EventArgs e)
        {
            bool checkAll = selectedCount != confirmationSelections.Count;
            foreach (var selection in confirmationSelections)
                selection.Checked = checkAll;
        }

        private async Task RunOperation(string status, Func<Task> operation)
        {
            if (busy)
                return;

            busy = true;
            btnRefresh.Enabled = false;
            btnRefresh.Text = status;
            splitContainer1.Panel2.Enabled = false;
            UpdateActionButtons();
            try
            {
                await operation();
            }
            finally
            {
                if (!IsDisposed)
                {
                    busy = false;
                    btnRefresh.Enabled = true;
                    btnRefresh.Text = "Refresh";
                    splitContainer1.Panel2.Enabled = true;
                    UpdateActionButtons();
                }
            }
        }

        private Task SubmitSelection(bool confirm)
        {
            var selected = confirmationSelections.Where(selection => selection.Checked)
                .Select(selection => (Confirmation)selection.Tag).ToArray();
            if (selected.Length == 0)
                return Task.CompletedTask;

            return RunOperation(confirm ? "Confirming..." : "Cancelling...", async () =>
            {
                string error = null;
                try
                {
                    bool success = await Task.Run(() =>
                    {
                        if (selected.Length == 1)
                            return confirm ? steamAccount.AcceptConfirmation(selected[0]) : steamAccount.DenyConfirmation(selected[0]);

                        return confirm ? steamAccount.AcceptMultipleConfirmations(selected) : steamAccount.DenyMultipleConfirmations(selected);
                    });
                    if (!success)
                        error = "Steam did not report success. Check the updated list before retrying.";
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }

                if (IsDisposed)
                    return;

                await LoadData();
                if (error != null && !IsDisposed)
                    MessageBox.Show(this, error, "Trade Confirmations", MessageBoxButtons.OK, MessageBoxIcon.Error);
            });
        }

        private async void btnConfirm_Click(object sender, EventArgs e)
        {
            await SubmitSelection(true);
        }

        private async void btnCancel_Click(object sender, EventArgs e)
        {
            await SubmitSelection(false);
        }

        private async void btnRefresh_Click(object sender, EventArgs e)
        {
            await RunOperation("Refreshing...", LoadData);
        }

        private async void ConfirmationFormWeb_Shown(object sender, EventArgs e)
        {
            await RunOperation("Refreshing...", LoadData);
        }
    }
}
