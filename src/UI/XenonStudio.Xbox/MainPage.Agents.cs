using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;
using Windows.System.Profile;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Shapes;
using XenonStudio.Xbox.Interop;
using XenonStudio.Xbox.Models;
using XenonStudio.Xbox.Services;
using XenonStudio.Xbox.Services.AI;

namespace XenonStudio.Xbox
{
    public sealed partial class MainPage : Page
    {
        // ---- Agents & Panoramic DAG Canvas ----

        private async Task RefreshAgentsViewAsync()
        {
            List<AgentProfileView> agents = XenonCoreBridge.ListAgents();
            AgentsListView.ItemsSource = agents;

            _suppressComposerAgentChanged = true;
            try
            {
                ComposerAgentCombo.ItemsSource = agents;
                AgentProfileView match = agents.FirstOrDefault(a => string.Equals(a.Id, _settings.SelectedAgentId, StringComparison.OrdinalIgnoreCase));
                ComposerAgentCombo.SelectedItem = match ?? agents.FirstOrDefault();
            }
            finally
            {
                _suppressComposerAgentChanged = false;
            }
            UpdateComposerSummary();

            List<TaskViewModel> tasks = XenonCoreBridge.ListTasks();
            TasksListView.ItemsSource = tasks;
            RebuildTaskGraphCanvas(tasks);
            UpdateAgentBeacon(tasks);

            CoreCallResult graph = XenonCoreBridge.GetTaskGraph();
            TaskGraphText.Text = graph.Ok ? graph.RawJson : string.Empty;

            CommsListView.ItemsSource = XenonCoreBridge.GetCommsSummary(null, 25);
            await PersistOrchestrationAsync();
            await RefreshTelemetryStripAsync();
        }

        private void RebuildTaskGraphCanvas(List<TaskViewModel> tasks)
        {
            TaskGraphCanvas.Children.Clear();
            if (tasks == null || tasks.Count == 0)
            {
                TaskGraphMetaText.Text = Loc("0 nœud — créez une tâche pour voir le graphe", "0 nodes — create a task to render the DAG");
                TextBlock empty = new TextBlock
                {
                    Text = Loc("Aucune tâche dans le graphe. Utilisez « Ajouter » ci-dessous.", "No tasks in the graph yet. Use 'Add' below."),
                    FontFamily = (FontFamily)Application.Current.Resources["RaMonoFont"],
                    FontSize = 12,
                    Foreground = GetResourceBrush("RaTextMutedBrush")
                };
                Canvas.SetLeft(empty, 20);
                Canvas.SetTop(empty, 72);
                TaskGraphCanvas.Children.Add(empty);
                TaskGraphCanvas.Width = 600;
                TaskGraphCanvas.Height = 180;
                return;
            }

            Dictionary<string, TaskViewModel> byId = new Dictionary<string, TaskViewModel>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < tasks.Count; i++) byId[tasks[i].Id] = tasks[i];

            Dictionary<string, int> layerMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < tasks.Count; i++)
            {
                ComputeTaskLayer(tasks[i].Id, byId, layerMap, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            }

            const double nodeW = 196;
            const double nodeH = 60;
            const double colStep = 240;
            const double rowStep = 76;

            Dictionary<int, int> rowCounts = new Dictionary<int, int>();
            Dictionary<string, Windows.Foundation.Point> nodePositions = new Dictionary<string, Windows.Foundation.Point>(StringComparer.OrdinalIgnoreCase);
            int maxLayer = 0;
            int maxRow = 0;

            for (int i = 0; i < tasks.Count; i++)
            {
                TaskViewModel t = tasks[i];
                int layer = layerMap.ContainsKey(t.Id) ? layerMap[t.Id] : 0;
                int row = rowCounts.ContainsKey(layer) ? rowCounts[layer] : 0;
                rowCounts[layer] = row + 1;
                if (layer > maxLayer) maxLayer = layer;
                if (row > maxRow) maxRow = row;
                nodePositions[t.Id] = new Windows.Foundation.Point(20 + layer * colStep, 16 + row * rowStep);
            }

            TaskGraphCanvas.Width = Math.Max(700, 60 + (maxLayer + 1) * colStep);
            TaskGraphCanvas.Height = Math.Max(184, 36 + (maxRow + 1) * rowStep);

            Brush volt = GetResourceBrush("RaVoltBrush");
            Brush green = GetResourceBrush("RaSuccessBrush");
            Brush amber = GetResourceBrush("RaWarningBrush");
            Brush red = GetResourceBrush("RaDangerBrush");
            Brush indigo = GetResourceBrush("RaMutedIndigoBrush");
            Brush panelBg = GetResourceBrush("RaAnodizedSurfaceBrush");
            Brush rimBrush = GetResourceBrush("RaBorderStrongBrush");
            Brush textPrimary = GetResourceBrush("RaTextPrimaryBrush");
            Brush textSecondary = GetResourceBrush("RaTextSecondaryBrush");

            for (int i = 0; i < tasks.Count; i++)
            {
                TaskViewModel dst = tasks[i];
                Windows.Foundation.Point dstPos;
                if (!nodePositions.TryGetValue(dst.Id, out dstPos)) continue;
                for (int d = 0; d < dst.DependsOn.Count; d++)
                {
                    string depId = dst.DependsOn[d];
                    TaskViewModel src;
                    Windows.Foundation.Point srcPos;
                    if (!byId.TryGetValue(depId, out src) || !nodePositions.TryGetValue(depId, out srcPos)) continue;

                    double x1 = srcPos.X + nodeW;
                    double y1 = srcPos.Y + nodeH / 2;
                    double x2 = dstPos.X;
                    double y2 = dstPos.Y + nodeH / 2;
                    double midX = (x1 + x2) / 2;

                    Brush wireColor = indigo;
                    if (string.Equals(src.Status, "completed", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(dst.Status, "running", StringComparison.OrdinalIgnoreCase))
                    {
                        wireColor = volt;
                    }
                    else if (dst.IsBlocked)
                    {
                        wireColor = amber;
                    }

                    Polyline wire = new Polyline { Stroke = wireColor, StrokeThickness = 2, Opacity = 0.9 };
                    wire.Points.Add(new Windows.Foundation.Point(x1, y1));
                    wire.Points.Add(new Windows.Foundation.Point(midX, y1));
                    wire.Points.Add(new Windows.Foundation.Point(midX, y2));
                    wire.Points.Add(new Windows.Foundation.Point(x2, y2));
                    TaskGraphCanvas.Children.Add(wire);

                    Ellipse outPort = new Ellipse { Width = 7, Height = 7, Fill = wireColor };
                    Canvas.SetLeft(outPort, x1 - 3.5);
                    Canvas.SetTop(outPort, y1 - 3.5);
                    TaskGraphCanvas.Children.Add(outPort);

                    Ellipse inPort = new Ellipse { Width = 7, Height = 7, Fill = wireColor };
                    Canvas.SetLeft(inPort, x2 - 3.5);
                    Canvas.SetTop(inPort, y2 - 3.5);
                    TaskGraphCanvas.Children.Add(inPort);
                }
            }

            for (int i = 0; i < tasks.Count; i++)
            {
                TaskViewModel t = tasks[i];
                Windows.Foundation.Point pos = nodePositions[t.Id];

                Brush led = indigo;
                if (string.Equals(t.Status, "completed", StringComparison.OrdinalIgnoreCase)) led = green;
                else if (string.Equals(t.Status, "running", StringComparison.OrdinalIgnoreCase)) led = volt;
                else if (string.Equals(t.Status, "failed", StringComparison.OrdinalIgnoreCase)) led = red;
                else if (t.IsBlocked) led = amber;

                StackPanel content = new StackPanel { Spacing = 3 };
                StackPanel topRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                topRow.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = led, VerticalAlignment = VerticalAlignment.Center });
                topRow.Children.Add(new TextBlock
                {
                    Text = t.Id + " · " + t.AssignedAgent,
                    FontFamily = (FontFamily)Application.Current.Resources["RaMonoFont"],
                    FontSize = 11,
                    Foreground = textSecondary
                });
                content.Children.Add(topRow);
                content.Children.Add(new TextBlock
                {
                    Text = t.Title.Length > 22 ? t.Title.Substring(0, 21) + "…" : t.Title,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = textPrimary
                });

                Button nodeBtn = new Button
                {
                    Width = nodeW,
                    Height = nodeH,
                    Padding = new Thickness(10, 6, 10, 6),
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = panelBg,
                    BorderBrush = t.IsBlocked ? amber : (string.Equals(t.Status, "running", StringComparison.OrdinalIgnoreCase) ? volt : rimBrush),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Content = content,
                    Tag = t
                };
                nodeBtn.Click += (s, args) =>
                {
                    TaskViewModel clicked = ((Button)s).Tag as TaskViewModel;
                    if (clicked != null) TasksListView.SelectedItem = clicked;
                };
                Canvas.SetLeft(nodeBtn, pos.X);
                Canvas.SetTop(nodeBtn, pos.Y);
                TaskGraphCanvas.Children.Add(nodeBtn);
            }

            TaskGraphMetaText.Text = string.Format(
                "{0} nœud(s) · {1} prêt · {2} bloqué",
                tasks.Count,
                tasks.Count(x => x.IsReady),
                tasks.Count(x => x.IsBlocked));
        }

        private int ComputeTaskLayer(
            string id,
            Dictionary<string, TaskViewModel> byId,
            Dictionary<string, int> memo,
            HashSet<string> visiting)
        {
            int cached;
            if (memo.TryGetValue(id, out cached)) return cached;
            if (!visiting.Add(id)) return 0;

            TaskViewModel t;
            int maxDep = -1;
            if (byId.TryGetValue(id, out t) && t.DependsOn != null)
            {
                for (int i = 0; i < t.DependsOn.Count; i++)
                {
                    int depLayer = ComputeTaskLayer(t.DependsOn[i], byId, memo, visiting);
                    if (depLayer > maxDep) maxDep = depLayer;
                }
            }
            visiting.Remove(id);
            int layer = maxDep + 1;
            memo[id] = layer;
            return layer;
        }

        private async void OnCreateCustomAgentClick(object sender, RoutedEventArgs e)
        {
            CoreCallResult res = XenonCoreBridge.CreateCustomAgent(
                CustomAgentIdBox.Text,
                CustomAgentNameBox.Text,
                CustomAgentIdBox.Text,
                CustomAgentRoleBox.Text,
                CustomAgentPromptBox.Text);
            AgentsStatusText.Text = res.Ok ? Loc("Agent personnalisé créé.", "Custom agent created.") : (res.Error ?? res.RawJson);
            if (res.Ok)
            {
                CustomAgentIdBox.Text = string.Empty;
                CustomAgentNameBox.Text = string.Empty;
                CustomAgentRoleBox.Text = string.Empty;
                CustomAgentPromptBox.Text = string.Empty;
                await RefreshAgentsViewAsync();
            }
        }

        private async void OnDeleteCustomAgentClick(object sender, RoutedEventArgs e)
        {
            AgentProfileView a = AgentsListView.SelectedItem as AgentProfileView;
            if (a == null || !a.Custom) return;
            CoreCallResult res = XenonCoreBridge.DeleteCustomAgent(a.Id);
            AgentsStatusText.Text = res.Ok ? Loc("Agent supprimé.", "Agent deleted.") : (res.Error ?? res.RawJson);
            await RefreshAgentsViewAsync();
        }

        private async void OnCreateTaskClick(object sender, RoutedEventArgs e)
        {
            string depsRaw = NewTaskDepsBox.Text ?? string.Empty;
            List<string> deps = depsRaw.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(d => d.Trim())
                .Where(d => d.Length > 0)
                .ToList();
            CoreCallResult res = XenonCoreBridge.CreateTask(NewTaskTitleBox.Text, string.Empty, NewTaskAgentBox.Text, deps, 2);
            AgentsStatusText.Text = res.Ok ? Loc("Tâche ajoutée au DAG.", "Task added to DAG.") : (res.Error ?? res.RawJson);
            if (res.Ok)
            {
                NewTaskTitleBox.Text = string.Empty;
                NewTaskDepsBox.Text = string.Empty;
                await RefreshAgentsViewAsync();
            }
        }

        private async Task TransitionSelectedTaskAsync(string status)
        {
            TaskViewModel t = TasksListView.SelectedItem as TaskViewModel;
            if (t == null) return;
            CoreCallResult res = XenonCoreBridge.TransitionTask(t.Id, status);
            AgentsStatusText.Text = res.Ok ? t.Id + " → " + status : (res.Error ?? res.RawJson);
            await RefreshAgentsViewAsync();
        }

        private async void OnTaskStartClick(object sender, RoutedEventArgs e) { await TransitionSelectedTaskAsync("running"); }
        private async void OnTaskCompleteClick(object sender, RoutedEventArgs e) { await TransitionSelectedTaskAsync("completed"); }
        private async void OnTaskFailClick(object sender, RoutedEventArgs e) { await TransitionSelectedTaskAsync("failed"); }
        private async void OnTaskCancelClick(object sender, RoutedEventArgs e)
        {
            if (_agentCts != null && !_agentCts.IsCancellationRequested)
            {
                _agentCts.Cancel();
            }
            await TransitionSelectedTaskAsync("cancelled");
        }

        private async void OnRunAgentTaskClick(object sender, RoutedEventArgs e)
        {
            TaskViewModel selected = TasksListView.SelectedItem as TaskViewModel;
            if (selected == null)
            {
                AgentsStatusText.Text = Loc("Sélectionnez d'abord une tâche dans le DAG.", "Select a task in the DAG first.");
                return;
            }
            await ExecuteAgentTaskInternalAsync(selected);
        }

        private async void OnRunReadyDagClick(object sender, RoutedEventArgs e)
        {
            List<TaskViewModel> ready = XenonCoreBridge.ListTasks().Where(t => t.IsReady).ToList();
            if (ready.Count == 0)
            {
                AgentsStatusText.Text = Loc("Aucune tâche prête dans le DAG.", "No ready tasks in the DAG.");
                return;
            }

            int succeeded = 0;
            for (int i = 0; i < ready.Count; i++)
            {
                if (_isUnloaded) break;
                AgentRunResult run = await ExecuteAgentTaskInternalAsync(ready[i]);
                if (run != null && run.Ok)
                {
                    succeeded++;
                }
                else if (run != null && run.Cancelled)
                {
                    break;
                }
            }
            AgentsStatusText.Text = string.Format(
                Loc("Exécution DAG terminée : {0}/{1} tâche(s) réussie(s).", "DAG execution finished: {0}/{1} task(s) succeeded."),
                succeeded,
                ready.Count);
        }

        private async Task<AgentRunResult> ExecuteAgentTaskInternalAsync(TaskViewModel task)
        {
            if (task == null) return null;
            List<AgentProfileView> agents = XenonCoreBridge.ListAgents();
            AgentProfileView profile = agents.FirstOrDefault(
                a => string.Equals(a.Id, task.AssignedAgent, StringComparison.OrdinalIgnoreCase));

            CancelAndDisposeCts(ref _agentCts);
            CancellationTokenSource runCts = new CancellationTokenSource();
            _agentCts = runCts;
            RunAgentTaskBtn.IsEnabled = false;
            RunReadyDagBtn.IsEnabled = false;
            BeginBusy(Loc("Agent IA en cours…", "AI Agent running…"));

            try
            {
                AgentRunResult res = await AgentExecutionService.ExecuteTaskAsync(
                    task,
                    profile,
                    _settings,
                    IsEn,
                    EnsurePermissionAsync,
                    RefreshAgentsViewAsync,
                    msg =>
                    {
                        if (!_isUnloaded && Dispatcher != null)
                        {
                            var _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                            {
                                AgentsStatusText.Text = msg;
                                SetHorizonState("busy", msg);
                            });
                        }
                    },
                    runCts.Token);

                AgentsStatusText.Text = res.Ok
                    ? string.Format(Loc("OK · {0} étape(s), {1} outil(s), {2} tok", "OK · {0} step(s), {1} tool(s), {2} tok"), res.StepsExecuted, res.ToolsCalled, res.TotalTokens)
                    : (res.ErrorMessage ?? Loc("Échec agent.", "Agent failed."));
                await RefreshFilesListAsync();
                await RefreshAgentsViewAsync();
                return res;
            }
            finally
            {
                RunAgentTaskBtn.IsEnabled = true;
                RunReadyDagBtn.IsEnabled = true;
                EndBusy();
                if (ReferenceEquals(_agentCts, runCts))
                {
                    _agentCts = null;
                }
                runCts.Dispose();
            }
        }

        private string SelectedPermKind()
        {
            ComboBoxItem item = PermKindCombo.SelectedItem as ComboBoxItem;
            return item != null ? item.Content.ToString() : "read_file";
        }

        private async void OnPermitSessionClick(object sender, RoutedEventArgs e)
        {
            CoreCallResult res = XenonCoreBridge.DecidePermission(SelectedPermKind(), "allow_session");
            PermissionAuditText.Text = res.RawJson;
            await PersistOrchestrationAsync();
        }

        private async void OnDenyPermissionClick(object sender, RoutedEventArgs e)
        {
            CoreCallResult res = XenonCoreBridge.DecidePermission(SelectedPermKind(), "deny");
            PermissionAuditText.Text = res.RawJson;
            await PersistOrchestrationAsync();
        }

        private void OnRefreshAuditClick(object sender, RoutedEventArgs e)
        {
            PermissionAuditText.Text = XenonCoreBridge.GetPermissionAudit(20).RawJson;
        }

        private async void OnValidatePluginClick(object sender, RoutedEventArgs e)
        {
            CoreCallResult res = XenonCoreBridge.ValidatePluginManifest(PluginManifestBox.Text);
            PluginValidationOutput.Text = res.RawJson;
            await PersistOrchestrationAsync();
        }

    }

}

