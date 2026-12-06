using System;
using System.Windows.Forms;
using System.IO;
using System.Linq;
using Aerial;
using System.Diagnostics;
using System.Collections.Generic;
using System.Net;
using System.Web.Script.Serialization;

namespace ScreenSaver
{
    public partial class SettingsForm : Form
    {
        private Aerial.VideoSurface previewSurface;
        private OverlaySettingsPanel overlayPanel;

        public SettingsForm()
        {
            InitializeComponent();
            
            LoadSettings();
            
            //timer to update the number of current downloads every second
            var myTimer = new Timer();
            myTimer.Tick += new EventHandler(updateNumCurrDownloads);
            myTimer.Interval = 1 * 1000; //1 second
            myTimer.Start();
        }

        /// <summary>
        /// Load display text from the Registry
        /// </summary>
        private void LoadSettings()
        {
            var settings = new RegSettings();
            //chkDifferentMonitorMovies.Checked = settings.DifferentMoviesOnDual;
            chkUseTimeOfDay.Checked = settings.UseTimeOfDay;
            //chkMultiscreenDisabled.Checked = settings.MultiscreenDisabled;
            chkCacheVideos.Checked = settings.CacheVideos;
            chkSoftwareRendering.Checked = settings.SoftwareRendering;
            cbMultiScreenMode.DataBindEnum(settings.MultiMonitorMode);
            cbVideoQuality.DataBindEnum(settings.VideoQuality);

            if (settings.CacheLocation == null || settings.CacheLocation == "")
            {
                txtCacheFolderPath.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aerial").ToString();
            }
            else
            {
                txtCacheFolderPath.Text = settings.CacheLocation;
            }

            // Empty means "use the bundled catalog" - leave the box empty rather than showing
            // the old Apple feed URL, which is dead and is no longer the actual default.
            changeVideoSourceText.Text = settings.JsonURL ?? "";
            
            changeCacheLocationButton.Enabled = settings.CacheVideos;

            ShowSpace();

            // The player must exist first: building the tree selects a node, which fires
            // tvChosen_AfterSelect and starts a preview.
            InitPlayer();

            PopulateChosenVideoGroup();
        }

        /// <summary>Width of <see cref="tabs"/> in the designer file, at 96 DPI.</summary>
        private const float DesignTabsWidth = 570f;

        /// <summary>
        /// Adds the Overlays tab, which is built in code. Called from Load, after WinForms has
        /// scaled the designer's controls for the monitor's DPI (see app.config). That pass does
        /// not reach a control added in code - neither before it nor after - so the panel is
        /// scaled here by however much the dialog was actually scaled. Later DPI changes, such
        /// as dragging the dialog to another monitor, do reach it.
        /// </summary>
        private void InitOverlayTab()
        {
            overlayPanel = new OverlaySettingsPanel(new RegSettings().Overlay);
            var factor = tabs.Width / DesignTabsWidth;
            if (Math.Abs(factor - 1f) > 0.01f) overlayPanel.Scale(new System.Drawing.SizeF(factor, factor));
            overlayPanel.Dock = DockStyle.Fill;
            var tab = new TabPage("Overlays") { UseVisualStyleBackColor = true };
            tab.Controls.Add(overlayPanel);
            tabs.TabPages.Insert(1, tab);
        }

        private void InitPlayer()
        {
            // The WPF video surface lives inside a WinForms ElementHost. None of the old WMP
            // setup survives: MediaElement has no context menu, no chrome and no error dialogs.
            previewSurface = new Aerial.VideoSurface(enableCrossfade: false,
                                                    crossfadeDuration: TimeSpan.Zero);
            playerHost.Child = previewSurface;
        }


        private void PopulateChosenVideoGroup()
        {
            var movies = AerialContext.GetAllMovies();
            movies.Sort();
            if (movies.Count == 0) return; // error

            AddHumanNumbers(movies);

            var selected = new RegSettings().ChosenMovies.Split(';').ToList();
            tvChosen.BuildTree(movies, selected);
        }

        private void tvChosen_AfterSelect(object sender, TreeViewEventArgs e)
        {
            Trace.WriteLine("Selected tree element " + e.Node.FullPath);
            if (cbLivePreview.Checked && e.Node.FullPath.Contains("\\"))
            {
                var quality = cbVideoQuality.SelectedValue is RegSettings.VideoQualityEnum
                    ? (RegSettings.VideoQualityEnum)cbVideoQuality.SelectedValue
                    : new RegSettings().VideoQuality;
                string url = tvChosen.GetUrl(e.Node.FullPath, quality);
                previewSurface.PlaySingle(Caching.TryHit(url));
            }
        }

        private static void AddHumanNumbers(List<Asset> movies)
        {
            int n = 1;
            for (int i = 1; i < movies.Count; i++)
            {
                if (movies[i - 1].ShortName() == movies[i].ShortName())
                {
                    movies[i - 1].numeric = n;
                    n++;
                    movies[i].numeric = n;
                }
                else
                {
                    if (n != 1)
                    {
                        movies[i - 1].numeric = n;
                        n = 1;
                        movies[i].numeric = n;
                    }
                    else
                    {
                        movies[i - 1].numeric = 0;
                        movies[i].numeric = n;
                    }
                }
            }
            if (movies.Count > 0 && movies.Last().numeric == 1) movies.Last().numeric = 0;
        }

        void HideChosenVideoGroup()
        {
            // while developing
            tabs.TabPages.Remove(tabAbout);
            grpChosenVideos.Hide();
        }

        private void updateNumCurrDownloads(object sender, EventArgs e)
        {
            numOfCurrDown_lbl.Text = "# of files downloading: " + Caching.NumOfCurrentDownloads;
        }

        private void ShowSpace()
        {
            var cacheSize = NativeMethods.GetExplorerFileSize(Caching.GetDirectorySize());
            lblCacheSize.Text = "Current Cache Size: " + cacheSize;

            var cacheFree = NativeMethods.GetExplorerFileSize(Caching.CacheSpace());
            lblFreeSpace.Text = "Free Space Available on drive: " + cacheFree;

        }

        /// <summary>
        /// Save text into the Registry.
        /// </summary>
        private void SaveSettings()
        {
            var settings = new RegSettings();
            settings.MultiMonitorMode = (RegSettings.MultiMonitorModeEnum)cbMultiScreenMode.SelectedValue;
            settings.VideoQuality = (RegSettings.VideoQualityEnum)cbVideoQuality.SelectedValue;
            settings.UseTimeOfDay = chkUseTimeOfDay.Checked;
            settings.CacheVideos = chkCacheVideos.Checked;
            settings.SoftwareRendering = chkSoftwareRendering.Checked;
            if (overlayPanel != null) settings.Overlay = overlayPanel.Settings;

            string oldCacheDirectory = settings.CacheLocation;
            settings.CacheLocation = txtCacheFolderPath.Text;
            settings.JsonURL = changeVideoSourceText.Text;

            settings.ChosenMovies = tvChosen.ConcatChosenEntities();

            settings.SaveSettings();

            Caching.UpdateCachePath(oldCacheDirectory, settings.CacheLocation);
        }


        private void okButton_Click(object sender, EventArgs e)
        {
            SaveSettings();
            Close();
        }

        private void cancelButton_Click(object sender, EventArgs e)
        {
            Close();
        }

        private void changeCacheLocationButton_Click(object sender, EventArgs e)
        {
            folderBrowserDialog.SelectedPath = txtCacheFolderPath.Text;
            DialogResult result = folderBrowserDialog.ShowDialog();
            if (result == DialogResult.OK)
            {
                txtCacheFolderPath.Text = folderBrowserDialog.SelectedPath;
            }
            ShowSpace();
        }

        private void chkCacheVideos_CheckedChanged(object sender, EventArgs e)
        {
            changeCacheLocationButton.Enabled = chkCacheVideos.Checked;
        }

        private void SettingsForm_Load(object sender, EventArgs e)
        {
            InitOverlayTab();
            this.lblVersion.Text = "Current Version " + AssemblyVersion.ExecutingAssemblyVersion + " (" + AssemblyVersion.CompileDate.ToShortDateString() + ")";
        }

        private void lblVersion_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            ProcessStartInfo sInfo = new ProcessStartInfo(getLatestReleaseURI());
            Process.Start(sInfo);
        }

        private void btnOpenCache_Click(object sender, EventArgs e)
        {
            Process.Start(Caching.CacheFolder);
        }

        /// <summary>Opens the folder holding aerial.log, so a problem can be reported with it.</summary>
        private void btnOpenLogFolder_Click(object sender, EventArgs e)
        {
            try
            {
                var folder = Log.FilePath != null
                    ? Path.GetDirectoryName(Log.FilePath)
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                   "Aerial", "logs");
                Directory.CreateDirectory(folder);
                Process.Start(folder);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not open the log folder: " + ex.Message, "Aerial");
            }
        }

        private void btnPurgeCache_Click(object sender, EventArgs e)
        {
            if (MessageBox.Show("Are you sure you want to delete all cached files?", "Delete Cache?") == DialogResult.OK)
            {
                Caching.DeleteCache();
            }
            ShowSpace();
        }


        private void timerDiskUpdate_Tick(object sender, EventArgs e)
        {
            ShowSpace();
        }

        private string getLatestReleaseURI()
        {
            string releaseData = "";

            using (WebClient w = new WebClient())
            {
                w.Headers.Add("User-Agent: Other");  //github will give a 403 if we don't define the user agent
                try
                {
                    releaseData = w.DownloadString(AerialGlobalVars.githubLatestReleaseDetails);
                } catch (WebException)
                {
                    //if we have an error reading the release data, just use the standard URL for all releases (AKA do nothing here)
                }
            }
            var deserializedData = new JavaScriptSerializer().Deserialize<dynamic>(releaseData);

            string githubURL = "";

            if (String.IsNullOrEmpty(releaseData))
            {
                githubURL = AerialGlobalVars.githubAllReleases; //URL for all releases
            } else
            {
                githubURL = deserializedData["html_url"];
            }

            return githubURL;
        }

        private void videoSourceResetButton_Click(object sender, EventArgs e)
        {
            // Reset to the default, which is the bundled catalog (empty JsonURL), not the old
            // (now dead) Apple feed URL.
            changeVideoSourceText.Text = "";
        }


        private void fullDownloadBtn_Click(object sender, EventArgs e)
        {
            var movies = AerialContext.GetAllMovies();


            var cacheFree = NativeMethods.GetExplorerFileSize(Caching.CacheSpace());
            // 4K files are several times larger, so the old flat "over 10GB" figure understated it badly.
            var quality = (RegSettings.VideoQualityEnum)cbVideoQuality.SelectedValue;
            var estimate = quality == RegSettings.VideoQualityEnum.Hevc4k ? "40GB" : "10GB";
            if (MessageBox.Show("Downloading all videos at the selected quality may take over " + estimate +
                                " of space, do you want to proceed? " +
                                "(You currently have " + cacheFree + " of space free)", "Download?", MessageBoxButtons.YesNo) != DialogResult.Yes)
            {
                //don't download if user cancels
                return;
            }

            try
            {
                foreach (var movie in movies)
                {
                    // Cache the encoding that will actually be played, not always the H.264 one.
                    var url = movie.ResolveUrl(quality);
                    if (string.IsNullOrWhiteSpace(url)) continue;

                    if (!Caching.IsHit(url))
                    {
                        Caching.StartDelayedCache(url);
                        Trace.WriteLine("Downloading " + url);
                    } else
                    {
                        Trace.WriteLine(url + " is already cached");
                    }
                }
            } catch (WebException err)
            {
                Trace.WriteLine("Error downloading all videos: " + err.ToString());
            }
        }
    }
}
