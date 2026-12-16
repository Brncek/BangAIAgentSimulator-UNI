using System.Windows;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using BangSimulatorGui.Other;
using BangSimulatorLib.Agent;
using BangSimulatorLib.Game;
using BangSimulatorLib.Statistics;
using Microsoft.Win32;
using OllamaSharp.Models.Exceptions;
using ScottPlot.Colormaps;

namespace BangSimulatorGui.Model
{
    public class AgentMenuItem : StackPanel
    {
        private string name;

        private ComboBox agentTypeBox = new();
        private ComboBox comboboxRole = new();

        private StackPanel pythonIdPanel = new();
        private TextBox pythonIdBox = new();


        private StackPanel ollamaUrlPanel = new();
        private TextBox ollamaUrl = new();

        private StackPanel ollamaModelPanel = new();
        private readonly ComboBox ollamaModel = new() { IsEditable = true, IsTextSearchEnabled = false };
        private readonly TextBlock ollamaModelStatus = new() { TextWrapping = TextWrapping.Wrap, Width = 194 };
        private CancellationTokenSource? ollamaLookup;

        private StackPanel savePathPanel = new();
        private TextBox savePathBox = new();

        private StackPanel loadPathPanel = new();
        private TextBox loadPathBox = new();

        private StackPanel evalPanel = new();
        private CheckBox evalModCheckBox = new();

        private StackPanel terminalPanel = new();
        private CheckBox terminalCheckBox = new();

        private bool agentTypeAdded = false;

        public AgentMenuItem(string name)
        {
            this.HorizontalAlignment = HorizontalAlignment.Left;

            this.name = name;

            this.Margin = new Thickness(5, 5, 5, 5);

            var nameBox = new TextBlock();
            nameBox.Text = name;
            nameBox.FontSize = 15;
            nameBox.Margin = new Thickness(2);
            nameBox.FontWeight = FontWeights.DemiBold;

            agentTypeBox.HorizontalAlignment = HorizontalAlignment.Left;
            agentTypeBox.ItemsSource = Enum.GetValues(typeof(AgentType));
            agentTypeBox.SelectedIndex = 0;
            agentTypeBox.Margin = new Thickness(2);
            agentTypeBox.Width = 195;


            StackPanel[] panels =
            {
                pythonIdPanel, savePathPanel, loadPathPanel, evalPanel, terminalPanel, ollamaModelPanel, ollamaUrlPanel
            };

            foreach(var panel in panels)
            {
                panel.Orientation = System.Windows.Controls.Orientation.Horizontal;
                panel.Margin = new Thickness(2);
            }

            comboboxRole.HorizontalAlignment = HorizontalAlignment.Left;
            comboboxRole.ItemsSource = Enum.GetValues(typeof(AgentRole));
            comboboxRole.SelectedIndex = 4;
            comboboxRole.Margin = new Thickness(2);
            comboboxRole.Width = 195;

            comboboxRole.SelectionChanged += (x, y) =>
            {
                LostFocusOV();
            };

            agentTypeBox.SelectionChanged += (x, y) =>
            {
                AgentTypeLostFocus();
            };

            nameBox.Width = 58;
            nameBox.FontSize = 12;
            nameBox.VerticalAlignment = VerticalAlignment.Center;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            comboboxRole.Width = 102;
            agentTypeBox.Width = 117;
            row.Children.Add(nameBox);
            row.Children.Add(comboboxRole);
            row.Children.Add(agentTypeBox);
            Children.Add(row);

            agentTypeBox.Visibility = Visibility.Collapsed;

            //----------------------------------------------------------------

            var pyIdLabel = new TextBlock();
            pyIdLabel.Text = "Py agent ID";
            pyIdLabel.Width = 75;
            
            pythonIdBox.Width = 120;

            pythonIdBox.LostFocus += (x, y) =>
            {
                if (int.TryParse(pythonIdBox.Text, out int i))
                {
                    if (i < 0)
                    {
                        pythonIdBox.Text = string.Empty;
                    }
                }
                else
                {
                    pythonIdBox.Text = string.Empty;
                }
            };

            pythonIdPanel.Children.Add(pyIdLabel);
            pythonIdPanel.Children.Add(pythonIdBox);

            pythonIdPanel.Visibility = Visibility.Collapsed;
            this.Children.Add(pythonIdPanel);

            //----------------------------------------------------------------

            var ollamaPath = new TextBlock();
            ollamaPath.Text = "Ollama URL";
            ollamaPath.Width = 75;

            ollamaUrl.Width = 120;

            ollamaUrl.Text = OllamaAgent.DefaultUrl;
            AutomationProperties.SetName(ollamaUrl, "Ollama server URL");
            ollamaUrl.TextChanged += async (_, _) => await RefreshOllamaModelsAsync();

            ollamaUrlPanel.Children.Add(ollamaPath);
            ollamaUrlPanel.Children.Add(ollamaUrl);

            ollamaUrlPanel.Visibility = Visibility.Collapsed;
            this.Children.Add(ollamaUrlPanel);

            //----------------------------------------------------------------

            var ollamaModelLabel = new TextBlock();
            ollamaModelLabel.Text = "Model";
            ollamaModelLabel.Width = 75;

            ollamaModel.Width = 170;
            ollamaModel.ToolTip = "Choose a model from the server or enter its exact name.";
            AutomationProperties.SetName(ollamaModel, "Ollama model");
            var refreshModels = new Button
            {
                Content = "↻", Width = 28, Padding = new Thickness(0),
                Margin = new Thickness(4, 0, 0, 0), ToolTip = "Reload models from the Ollama server"
            };
            AutomationProperties.SetName(refreshModels, "Reload Ollama models");
            refreshModels.Click += async (_, _) => await RefreshOllamaModelsAsync(debounce: false);

            var modelRow = new StackPanel { Orientation = Orientation.Horizontal };
            modelRow.Children.Add(ollamaModelLabel);
            modelRow.Children.Add(ollamaModel);
            modelRow.Children.Add(refreshModels);
            ollamaModelPanel.Orientation = Orientation.Vertical;
            ollamaModelStatus.Margin = new Thickness(75, 4, 0, 0);
            ollamaModelStatus.HorizontalAlignment = HorizontalAlignment.Left;
            AutomationProperties.SetLiveSetting(ollamaModelStatus, AutomationLiveSetting.Polite);
            ollamaModelPanel.Children.Add(modelRow);
            ollamaModelPanel.Children.Add(ollamaModelStatus);

            ollamaModelPanel.Visibility = Visibility.Collapsed;
            this.Children.Add(ollamaModelPanel);
            Loaded += async (_, _) => await RefreshOllamaModelsAsync();
            Unloaded += (_, _) => CancelOllamaLookup();

            //----------------------------------------------------------------

            var saveButton = new Button();
            saveButton.Click += (x, y) =>
            {
                SaveFileDialog dialog = new SaveFileDialog();

                if (dialog.ShowDialog()!.Value)
                {
                    savePathBox.Text = dialog.FileName;
                }
                else
                {
                    savePathBox.Text = string.Empty;
                }
            };

            var saveLabel = new TextBlock();
            saveLabel.Text = "Save path";
            saveLabel.Width = 75;

            saveButton.Content = "…";
            saveButton.Width = 28;
            saveButton.Padding = new Thickness(0);
            saveButton.ToolTip = "Choose checkpoint destination";

            savePathBox.Width = 100;

            savePathPanel.Children.Add(saveLabel);
            savePathPanel.Children.Add(savePathBox);
            savePathPanel.Children.Add(saveButton);

            savePathPanel.Visibility = Visibility.Collapsed;
            this.Children.Add(savePathPanel);

            //---------------------------------------------------------------

            var loadButton = new Button();
            loadButton.Click += (x, y) =>
            {
                OpenFileDialog dialog = new OpenFileDialog();

                if (dialog.ShowDialog()!.Value)
                {
                    loadPathBox.Text = dialog.FileName;
                }
                else
                {
                    loadPathBox.Text = string.Empty;
                }
            };

            loadButton.Content = "…";
            loadButton.Width = 28;
            loadButton.Padding = new Thickness(0);
            loadButton.ToolTip = "Choose checkpoint to load";

            var loadLabel = new TextBlock();
            loadLabel.Text = "Load path";
            loadLabel.Width = 75;

            loadPathBox.Width = 100;

            loadPathPanel.Children.Add(loadLabel);
            loadPathPanel.Children.Add(loadPathBox);
            loadPathPanel.Children.Add(loadButton);

            loadPathPanel.Visibility = Visibility.Collapsed;
            this.Children.Add(loadPathPanel);

            //---------------------------------------------------------------

            var evalLabel = new TextBlock();
            evalLabel.Text = "Evaluation";
            evalLabel.Width = 75;

            evalPanel.Children.Add(evalLabel);
            evalPanel.Children.Add(evalModCheckBox);

            evalPanel.Visibility = Visibility.Collapsed;
            this.Children.Add(evalPanel);

            //----------------------------------------------------------------

            var terminalLabel = new TextBlock();
            terminalLabel.Text = "Py terminal";
            terminalLabel.Width = 75;

            terminalPanel.Children.Add(terminalLabel);
            terminalPanel.Children.Add(terminalCheckBox);

            terminalPanel.Visibility = Visibility.Collapsed;
            this.Children.Add(terminalPanel);

            //---------------------------------------------------------------

        }

        public void PreselectRole(int index)
        {
            comboboxRole.SelectedIndex = index;
            LostFocusOV();
        }

        public string? GetLabel()
        {
            if (comboboxRole.SelectedIndex == 4) return null;

            PlayerRole role = (PlayerRole)(int)comboboxRole.SelectedItem;
            var agentType = (AgentType)agentTypeBox.SelectedItem;
            return $"({role.ToString()}/{agentType.ToString()})";
        }

        public SimulatorSettingsPlayer GetSettings()
        {
            if (!int.TryParse(pythonIdBox.Text, out int id) || id < 0)
            {
                id = 0;
            }

            return new()
            {
                Role = (AgentRole)comboboxRole.SelectedItem,
                Type = (AgentType)agentTypeBox.SelectedItem,
                PythonId = id,
                SavePath = savePathBox.Text,
                LoadPath = loadPathBox.Text,
                EvalMode = evalModCheckBox.IsChecked!.Value,
                PyTerminal = terminalCheckBox.IsChecked!.Value,
                OllamaUrl = ollamaUrl.Text,
                Model = ollamaModel.Text
            };
        }

        public void LoadSettings(SimulatorSettingsPlayer settings)
        {
            comboboxRole.SelectedItem = settings.Role;
            agentTypeBox.SelectedItem = settings.Type;
            pythonIdBox.Text = $"{settings.PythonId}";
            savePathBox.Text = settings.SavePath;
            loadPathBox.Text = settings.LoadPath;
            evalModCheckBox.IsChecked = settings.EvalMode;
            terminalCheckBox.IsChecked = settings.PyTerminal;
            ollamaUrl.Text = settings.OllamaUrl;
            ollamaModel.Text = settings.Model;

            LostFocusOV();
            AgentTypeLostFocus();
        }


        public Player? GetSelectedPlayer(bool profileAgent, bool stepping, Action<string> terminalPrint)
        {
            if (comboboxRole.SelectedIndex == 4) return null;

            PlayerRole role = (PlayerRole)(int)comboboxRole.SelectedItem;

            IAgent agent;

            if (!int.TryParse(pythonIdBox.Text, out int id) || id < 0)
            {
                id = 0;
            }

            switch((AgentType)agentTypeBox.SelectedItem)
            {
                case AgentType.Scripted: 
                    agent = new ScriptedAgent(); break;
                case AgentType.TurboScripted:
                    agent = new TurboScriptedAgent(); break;
                case AgentType.Python:
                    agent = new PythonAgent(terminalPrint, terminalCheckBox.IsChecked!.Value, id); break;
                case AgentType.NetDQN:
                    agent = new DQNAgentNet(); break;
                case AgentType.Ollama:
                    agent = new OllamaAgent(ollamaUrl.Text, ollamaModel.Text, terminalPrint); break;
                default: agent = new RandomAgent(); break;
            }

            agent.SetEval(stepping || evalModCheckBox.IsChecked!.Value);
            
            if (loadPathBox.Text != string.Empty)
            {
                agent.Load(loadPathBox.Text);
            }

            /*
            if (savePathBox.Text != string.Empty)
            {
                agent.SetAutoSavePath(savePathBox.Text);
            }
            */

            if (profileAgent)
            {
                agent = new AgentProfiller(agent);
            }

            return new Player(role, agent);
        }

        public void DisableEdit(bool disable, bool continueMod)
        {
            if (!disable)
            {
                agentTypeBox.IsEnabled = false;
                comboboxRole.IsEnabled = false;
                pythonIdPanel.IsEnabled = false;
                loadPathPanel.IsEnabled = false;
                terminalPanel.IsEnabled = false;
                ollamaModelPanel.IsEnabled = false;
                ollamaUrlPanel.IsEnabled = false;

                if (continueMod)
                {
                    evalPanel.IsEnabled = true;
                    savePathPanel.IsEnabled = true;
                }
                else
                {
                    evalPanel.IsEnabled = false;
                    savePathPanel.IsEnabled = false;
                }
            }
            else
            {
                agentTypeBox.IsEnabled = true;
                comboboxRole.IsEnabled = true;
                pythonIdPanel.IsEnabled = true;
                savePathPanel.IsEnabled = true;
                loadPathPanel.IsEnabled = true;
                evalPanel.IsEnabled = true;
                terminalPanel.IsEnabled = true;
                ollamaModelPanel.IsEnabled = true;
                ollamaUrlPanel.IsEnabled = true;
            }
        }

        public bool IsEval()
        {
            return evalModCheckBox.IsChecked!.Value;
        }

        public string SaveLocation()
        {
            return savePathBox.Text;
        }

        private void LostFocusOV()
        {
            if (comboboxRole.SelectedIndex == 4 && agentTypeAdded == true)
            {
                agentTypeBox.Visibility = Visibility.Collapsed;
                agentTypeAdded = false;
                AgentTypeLostFocus();
            }
            else if (comboboxRole.SelectedIndex != 4 && agentTypeAdded == false)
            {

                agentTypeBox.Visibility = Visibility.Visible;
                agentTypeAdded = true;

                AgentTypeLostFocus();
            }
        }

        private void AgentTypeLostFocus()
        {
            var selected = (AgentType)agentTypeBox.SelectedItem;
            bool active = comboboxRole.SelectedIndex != 4;

            if (active && selected == AgentType.Python)
            {
                pythonIdPanel.Visibility = Visibility.Visible;
                terminalPanel.Visibility= Visibility.Visible;
            }
            else
            {
                pythonIdPanel.Visibility = Visibility.Collapsed;
                terminalPanel.Visibility = Visibility.Collapsed;
            }

            if (active && (selected == AgentType.Python || selected == AgentType.NetDQN))
            {
                savePathPanel.Visibility = Visibility.Visible;
                loadPathPanel.Visibility = Visibility.Visible;
                evalPanel.Visibility = Visibility.Visible;
            }
            else
            {
                savePathPanel.Visibility = Visibility.Collapsed;
                loadPathPanel.Visibility = Visibility.Collapsed;
                evalPanel.Visibility = Visibility.Collapsed;
            }

            if (active && selected == AgentType.Ollama)
            {
                ollamaModelPanel.Visibility = Visibility.Visible;
                ollamaUrlPanel.Visibility = Visibility.Visible;
                _ = RefreshOllamaModelsAsync();
            }
            else
            {
                CancelOllamaLookup();
                ollamaModelPanel.Visibility = Visibility.Collapsed;
                ollamaUrlPanel.Visibility = Visibility.Collapsed;
            }
        }

        private void CancelOllamaLookup()
        {
            ollamaLookup?.Cancel();
            ollamaLookup = null;
        }

        private async Task RefreshOllamaModelsAsync(bool debounce = true)
        {
            CancelOllamaLookup();
            if (!IsLoaded || ollamaModelPanel.Visibility != Visibility.Visible) return;

            string url = ollamaUrl.Text.Trim();
            SetOllamaModels([]);
            if (url.Length == 0)
            {
                ollamaModelStatus.Text = "Enter a server URL to list models.";
                return;
            }

            using var lookup = new CancellationTokenSource();
            ollamaLookup = lookup;
            ollamaModelStatus.Text = "Loading models…";
            try
            {
                if (debounce) await Task.Delay(TimeSpan.FromMilliseconds(350), lookup.Token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lookup.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                string[] models = await OllamaAgent.ListModelsAsync(url, timeout.Token);
                lookup.Token.ThrowIfCancellationRequested();
                SetOllamaModels(models);
                ollamaModelStatus.Text = models.Length == 0 ? "No models returned. Enter a name manually." : "";
            }
            catch (OperationCanceledException) when (lookup.IsCancellationRequested) { }
            catch (ArgumentException)
            {
                if (!lookup.IsCancellationRequested)
                    ollamaModelStatus.Text = "Enter a valid HTTP or HTTPS server URL.";
            }
            catch (Exception ex) when (ex is HttpRequestException or OllamaException or IOException or JsonException or OperationCanceledException)
            {
                if (!lookup.IsCancellationRequested)
                    ollamaModelStatus.Text = "Could not load models. Enter a name manually or retry.";
            }
            finally
            {
                if (ReferenceEquals(ollamaLookup, lookup)) ollamaLookup = null;
            }
        }

        private void SetOllamaModels(string[] models)
        {
            string text = ollamaModel.Text;
            ollamaModel.ItemsSource = models;
            ollamaModel.Text = text;
        }
    }
}
