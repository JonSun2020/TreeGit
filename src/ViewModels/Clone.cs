using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SourceGit.ViewModels
{
    public record TargetGroup(string Id, string Name, string Description);

    public class Clone : Popup
    {
        [Required(ErrorMessageResourceType = typeof(ValidationMessages), ErrorMessageResourceName = nameof(ValidationMessages.RemoteUrlRequired))]
        [CustomValidation(typeof(Clone), nameof(ValidateRemote))]
        public string Remote
        {
            get => _remote;
            set
            {
                if (SetProperty(ref _remote, value, true))
                    UseSSH = Models.Remote.IsSSH(value);
            }
        }

        public bool UseSSH
        {
            get => _useSSH;
            set => SetProperty(ref _useSSH, value);
        }

        public bool UseCredentialManager
        {
            get => _useCredentialManager;
            set => SetProperty(ref _useCredentialManager, value);
        }

        private bool UseSystemAuthentication => !_useSSH && _useCredentialManager;

        public string SSHKey
        {
            get => _sshKey;
            set => SetProperty(ref _sshKey, value);
        }

        [Required(ErrorMessageResourceType = typeof(ValidationMessages), ErrorMessageResourceName = nameof(ValidationMessages.ParentFolderRequired))]
        [CustomValidation(typeof(Clone), nameof(ValidateParentFolder))]
        public string ParentFolder
        {
            get => _parentFolder;
            set => SetProperty(ref _parentFolder, value, true);
        }

        public string Local
        {
            get => _local;
            set => SetProperty(ref _local, value);
        }

        public List<TargetGroup> Groups
        {
            get;
        }

        public int SelectedGroupIndex
        {
            get => _selectedGroupIndex;
            set => SetProperty(ref _selectedGroupIndex, value);
        }

        public bool CanAutoSelectGroup
        {
            get => _canAutoSelectGroup;
            private set => SetProperty(ref _canAutoSelectGroup, value);
        }

        public int Bookmark
        {
            get => _bookmark;
            set => SetProperty(ref _bookmark, value);
        }

        public string ExtraArgs
        {
            get => _extraArgs;
            set => SetProperty(ref _extraArgs, value);
        }

        public bool InitAndUpdateSubmodules
        {
            get;
            set;
        } = true;

        public Clone(string pageId)
        {
            _pageId = pageId;
            CanTerminate = true;

            Groups = new List<TargetGroup>();
            Groups.Add(new TargetGroup(string.Empty, "Auto", "Based-on Default Clone Dir"));
            Groups.Add(new TargetGroup(string.Empty, "No Group", "Uncategorized"));
            CollectGroups(Groups, Preferences.Instance.RepositoryNodes);

            var activeWorkspace = Preferences.Instance.GetActiveWorkspace();
            _defaultCloneDir = activeWorkspace?.DefaultCloneDir;
            if (string.IsNullOrEmpty(_defaultCloneDir))
                _defaultCloneDir = Preferences.Instance.GitDefaultCloneDir;

            ParentFolder = _defaultCloneDir;
        }

        public static ValidationResult ValidateRemote(string remote, ValidationContext _)
        {
            if (!Models.Remote.IsValidURL(remote))
                return new ValidationResult(App.Text("TreeGit.Message.CloneUrl"));
            return ValidationResult.Success;
        }

        public static ValidationResult ValidateParentFolder(string folder, ValidationContext _)
        {
            if (!Directory.Exists(folder))
                return new ValidationResult(App.Text("TreeGit.Message.PathMissing"));
            return ValidationResult.Success;
        }

        public override Task<bool> VerifyCredentialsAsync()
        {
            var clone = new Commands.Clone(_pageId, _parentFolder, _remote, _local, _useSSH ? _sshKey : "", _extraArgs);
            return VerifyRemoteAsync(_parentFolder, new Models.Remote { URL = _remote, PrivateSSHKey = _useSSH ? _sshKey : null }, scope: clone.CredentialScope, useManager: UseSystemAuthentication);
        }

        public override async Task<bool> Sure()
        {
            SetProgressDescription("TreeGit.Progress.Clone");

            var log = new CommandLog("Clone");
            Use(log);

            _cancellation = new CancellationTokenSource();
            var token = _cancellation.Token;
            try
            {
                var succ = await new Commands.Clone(_pageId, _parentFolder, _remote, _local, _useSSH ? _sshKey : "", _extraArgs) { UseCredentialManager = UseSystemAuthentication }
                    .WithCancellation(token)
                    .Use(log)
                    .ExecAsync();
                if (!succ || token.IsCancellationRequested)
                    return false;

                var path = _parentFolder;
                if (!string.IsNullOrEmpty(_local))
                {
                    path = Path.GetFullPath(Path.Combine(path, _local));
                }
                else
                {
                    var name = Path.GetFileName(_remote)!;
                    if (name.EndsWith(".git", StringComparison.Ordinal))
                        name = name.Substring(0, name.Length - 4);
                    else if (name.EndsWith(".bundle", StringComparison.Ordinal))
                        name = name.Substring(0, name.Length - 7);

                    path = Path.GetFullPath(Path.Combine(path, name));
                }

                if (!Directory.Exists(path))
                {
                    Models.Notification.Send(_pageId, App.Text("TreeGit.Repository.Missing"), true);
                    return false;
                }

                var setupSucceeded = true;
                if (_useSSH && !string.IsNullOrEmpty(_sshKey))
                {
                    setupSucceeded = await new Commands.Config(path)
                        .Use(log)
                        .SetAsync("remote.origin.sshkey", _sshKey);
                }

                if (UseSystemAuthentication)
                {
                    var modeSaved = await new Commands.Config(path).Use(log).SetAsync("sourcegit.credentialmanager", "true");
                    setupSucceeded &= modeSaved;
                    if (modeSaved) Native.RepositoryCredentials.SetCredentialManagerMode(path, true);
                }
                if (!setupSucceeded) OnCommandFailed(App.Text("TreeGit.Clone.SettingsIncomplete"));

                if (InitAndUpdateSubmodules && !token.IsCancellationRequested)
                {
                    var query = new Commands.QueryUpdatableSubmodules(path, true) { Log = log, CancellationToken = token };
                    var submodules = await query.GetResultAsync();
                    var modulesUpdated = query.Succeeded;
                    if (modulesUpdated && submodules.Count > 0)
                        modulesUpdated = await new Commands.Submodule(path)
                            .WithCancellation(token)
                            .Use(log)
                            .UpdateAsync(submodules, true, true, false);
                    if (!modulesUpdated && !token.IsCancellationRequested) OnCommandFailed(App.Text("Repository.SubmodulesPending"));
                    setupSucceeded &= modulesUpdated;
                }

                RepositoryNode parent = null;
                if (_selectedGroupIndex == 0) // Auto (Based-on Default Clone Dir)
                {
                    if (!string.IsNullOrEmpty(_defaultCloneDir))
                    {
                        var normalizedDefaultCloneDir = _defaultCloneDir.Replace('\\', '/').TrimEnd('/') + "/";
                        var normalizedParentFolder = _parentFolder.Replace('\\', '/').TrimEnd('/') + "/";
                        if (normalizedParentFolder.Length > normalizedDefaultCloneDir.Length &&
                            normalizedParentFolder.StartsWith(normalizedDefaultCloneDir, StringComparison.Ordinal))
                        {
                            var relativePath = normalizedParentFolder.Substring(normalizedDefaultCloneDir.Length);
                            parent = Preferences.Instance.FindOrCreateGroupRecursive(relativePath.TrimEnd('/'));
                        }
                    }
                }
                else if (_selectedGroupIndex > 0 && _selectedGroupIndex < Groups.Count) // Existing group
                {
                    parent = Preferences.Instance.FindNode(Groups[_selectedGroupIndex].Id);
                }

                var node = Preferences.Instance.FindOrAddNodeByRepositoryPath(path, parent, true);
                node.Bookmark = _bookmark;
                await node.UpdateStatusAsync(false, null);

                var launcher = App.GetLauncher();
                LauncherPage page = null;
                foreach (var one in launcher.Pages)
                {
                    if (one.Node.Id == _pageId)
                    {
                        page = one;
                        break;
                    }
                }

                Welcome.Instance.Refresh();
                launcher.OpenRepositoryInTab(node, page);

                return setupSucceeded && !token.IsCancellationRequested;
            }
            finally
            {
                log.Complete();
                _cancellation.Dispose();
                _cancellation = null;
            }
        }

        public override void Terminate()
        {
            // Just fire cancel event and UI will auto wait the `Sure` complete
            var _ = _cancellation?.CancelAsync();
        }

        private void CollectGroups(List<TargetGroup> outs, List<RepositoryNode> collections, string prefix = null)
        {
            foreach (var node in collections)
            {
                if (!node.IsRepository)
                {
                    var displayName = prefix != null ? $"{prefix}/{node.Name}" : node.Name;
                    outs.Add(new(node.Id, displayName, string.Empty));
                    CollectGroups(outs, node.SubNodes, displayName);
                }
            }
        }

        private string _pageId = string.Empty;
        private string _remote = string.Empty;
        private bool _useSSH = false;
        private bool _useCredentialManager = true;
        private string _sshKey = string.Empty;
        private string _parentFolder = string.Empty;
        private string _defaultCloneDir = string.Empty;
        private string _local = string.Empty;
        private string _extraArgs = string.Empty;
        private int _selectedGroupIndex = 0;
        private bool _canAutoSelectGroup = false;
        private int _bookmark = 0;
        private CancellationTokenSource _cancellation = null;
    }
}
