namespace ImageProcessor;

/// <summary>Lets the user adjust the sharpness threshold below which images are flagged as blurry.</summary>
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
        ClientSize = new Size(420, 170);

        var description = new Label
        {
            Text = "Images whose sharpness score is below this value are flagged as blurry.\n\n" +
                   "Typical phone photos score 300 to 4000. Motion-blurred or out-of-focus shots " +
                   "usually score under 100. Heavily smoothed images, such as beautified selfies, " +
                   "often land between 100 and 200. Raise the value to flag more, lower it to flag less.",
            Location = new Point(12, 12),
            Size = new Size(396, 90),
        };

        var label = new Label { Text = "Sharpness threshold:", AutoSize = true, Location = new Point(12, 112) };

        _thresholdInput = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 100000,
            DecimalPlaces = 0,
            Increment = 10,
            Value = (decimal)Math.Clamp(current, 0, 100000),
            Location = new Point(150, 109),
            Width = 100,
        };

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(252, 138), Size = new Size(75, 24) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(333, 138), Size = new Size(75, 24) };

        Controls.AddRange([description, label, _thresholdInput, ok, cancel]);
        AcceptButton = ok;
        CancelButton = cancel;
    }
}
