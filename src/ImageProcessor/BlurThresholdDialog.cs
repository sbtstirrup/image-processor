namespace ImageProcessor;

/// <summary>Lets the user adjust how blurred a picture's sharpest part must be for the picture to be flagged as blurry.</summary>
public sealed class BlurThresholdDialog : Form
{
    private readonly NumericUpDown _thresholdInput;

    public double Threshold => (double)_thresholdInput.Value;

    public BlurThresholdDialog(double current)
    {
        Text = "Blur Threshold";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Font;
        AutoScaleDimensions = new SizeF(7F, 15F);
        ClientSize = new Size(440, 232);

        var description = new Label
        {
            Text = "A picture is flagged as blurry when even its sharpest part is blurred. A subject " +
                   "in focus before a blurred background is not blurry, whatever share of the picture " +
                   "the background takes up.\n\n" +
                   "The blur figure is how many pixels the crispest edges in the picture are spread " +
                   "over, with the picture reduced to 1024 pixels on its longer side. A picture in " +
                   "focus scores 2 to 3, a slightly soft one about 4, one plainly blurred or shaken " +
                   "5 or more, a badly blurred one 8 or more.\n\n" +
                   "Lower the value to flag more, raise it to flag less.",
            Location = new Point(12, 12),
            Size = new Size(416, 152),
        };

        var label = new Label { Text = "Flag pictures with a blur of at least:", AutoSize = true, Location = new Point(12, 174) };

        _thresholdInput = new NumericUpDown
        {
            Minimum = 2.5m,
            Maximum = 24,
            DecimalPlaces = 1,
            Increment = 0.5m,
            Value = (decimal)Math.Clamp(Math.Round(current, 1), 2.5, 24),
            Location = new Point(228, 171),
            Width = 70,
        };

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(272, 200), Size = new Size(75, 24) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(353, 200), Size = new Size(75, 24) };

        Controls.AddRange([description, label, _thresholdInput, ok, cancel]);
        AcceptButton = ok;
        CancelButton = cancel;
    }
}
