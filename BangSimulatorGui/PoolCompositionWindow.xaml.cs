using System.Windows;
using System.Windows.Controls;
using BangSimulatorLib.Game;
using BangSimulatorTraining;

namespace BangSimulatorGui;

public partial class PoolCompositionWindow : Window
{
    private readonly TextBox[,] inputs = new TextBox[2, 4];
    public PoolComposition Composition { get; private set; }

    public PoolCompositionWindow(PoolComposition composition)
    {
        InitializeComponent();
        Composition = composition.Copy();
        foreach (var role in Enum.GetValues<PlayerRole>())
        {
            int row = (int)role + 1;
            var label = new TextBlock { Text = role.ToString(), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(label, row);
            CountsGrid.Children.Add(label);
            for (int stage = 0; stage < 2; stage++)
            {
                var input = new TextBox
                {
                    Text = (stage == 0 ? Composition.Scripted : Composition.Trained)[(int)role].ToString(),
                    Margin = new Thickness(0, 4, 12, 4)
                };
                System.Windows.Automation.AutomationProperties.SetName(input, $"{role}, stage {stage + 1}");
                inputs[stage, (int)role] = input;
                Grid.SetRow(input, row);
                Grid.SetColumn(input, stage + 1);
                CountsGrid.Children.Add(input);
                input.TextChanged += (_, _) => UpdateSummary();
            }
        }
        UpdateSummary();
    }

    private PoolComposition Read()
    {
        var result = new PoolComposition();
        for (int stage = 0; stage < 2; stage++)
            for (int role = 0; role < 4; role++)
            {
                if (!int.TryParse(inputs[stage, role].Text, out int count) || count < 0)
                    throw new ArgumentException("Agent counts must be nonnegative whole numbers.");
                (stage == 0 ? result.Scripted : result.Trained)[role] = count;
            }
        return result;
    }

    private void UpdateSummary()
    {
        if (inputs.Cast<TextBox?>().Any(input => input is null)) return;
        try { Summary.Text = $"{Read().Total} agents in total"; Error.Text = ""; }
        catch (ArgumentException) { Summary.Text = "Enter a count for every role."; }
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var result = Read();
            result.Validate();
            Composition = result;
            DialogResult = true;
        }
        catch (ArgumentException error) { Error.Text = error.Message; }
    }
}
