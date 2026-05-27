using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Threading;

namespace ProyectoProgramables
{
    public partial class Form1 : Form
    {
        // UI controls
        private System.Windows.Forms.ComboBox cbPorts;
        private System.Windows.Forms.Button btnRefreshPorts;
        private System.Windows.Forms.Button btnConnect;
        private System.Windows.Forms.Button btnForward;
        private System.Windows.Forms.Button btnLeft;
        private System.Windows.Forms.Button btnRight;
        private System.Windows.Forms.Button btnBack;
        private System.Windows.Forms.Button btnStop;
        private System.Windows.Forms.CheckBox chkUseController;
        private System.Windows.Forms.Button btnStartRecord;
        private System.Windows.Forms.Button btnStopRecord;
        private System.Windows.Forms.Button btnReplay;
        private System.Windows.Forms.Button btnSave;
        private System.Windows.Forms.Button btnLoad;
        private System.Windows.Forms.ListBox lbActions;
        private System.Windows.Forms.Timer controllerTimer;
        // Labels used by redesigned UI
        private System.Windows.Forms.Label lblConnStatus;
        private System.Windows.Forms.Label lblCtrlStatus;
        private System.Windows.Forms.Label lblCurrentCommand;
        // Drawing and path controls
        private System.Windows.Forms.PictureBox pbCanvas;
        private System.Windows.Forms.Button btnClearPath;
        private System.Windows.Forms.Button btnPlayPath;
        private System.Windows.Forms.NumericUpDown nudDistance;
        private System.Windows.Forms.ComboBox cbDistanceUnit;
        private System.Windows.Forms.Label lblDistance;
        private System.Windows.Forms.NumericUpDown nudPixelsPerUnit;
        private System.Windows.Forms.Label lblScale;

        // Serial port
        private System.IO.Ports.SerialPort serialPort;
        // Serial port used to receive controller commands from an external device (ESP32)
        private System.IO.Ports.SerialPort controllerSerial;
        private readonly object serialLock = new object();
        private System.Threading.CancellationTokenSource serialWriterCts;
        private System.Collections.Concurrent.BlockingCollection<string> serialWriteQueue;

        // Recording
        private bool recording = false;
        private List<string> recordedActions = new List<string>();
        private DateTime lastActionTime;

        // Controller state polling (XInput via Raw input is complex; simple polling of XInput using SharpDX or XInput API would be required)
        // To keep dependencies minimal we will implement a basic polling using XInput via P/Invoke for common Xbox controllers.
        // Background poller to avoid blocking UI if XInput calls are slow
        private System.Threading.Timer controllerPollTimer;

        // Replay
        private System.Threading.CancellationTokenSource replayCts;

        // Path drawing
        private List<System.Drawing.Point> pathPoints = new List<System.Drawing.Point>();
        private System.Drawing.Point? previewPoint;
        private double currentHeadingDeg = 0.0; // arbitrary initial heading

        // Assumptions for playback (tweakable)
        private const double RotationMsPerDegree = 8.0; // ms to rotate one degree (approx)
        private const double ForwardCmPerSecond = 10.0; // assumed forward speed in cm/s
        private const int DefaultAutonomousSpeed = 180;

        // Keyboard control
        private System.Windows.Forms.Timer keyboardTimer;
        private readonly List<string> activeKeys = new List<string>();
        private KeyMessageFilter keyFilter;

        public Form1()
        {
            InitializeComponent();
            // Do not run Init here because the designer may instantiate the form.
            // Init() will be called from Form1_Load when the form is running (not in design mode).
        }

        private void SerialWriterLoop(System.Threading.CancellationToken token)
        {
            try
            {
                foreach (var cmd in serialWriteQueue.GetConsumingEnumerable(token))
                {
                    if (token.IsCancellationRequested) break;
                    try
                    {
                        var port = serialPort;
                        if (port != null && port.IsOpen)
                        {
                            lock (serialLock)
                            {
                                port.WriteLine(cmd);
                            }
                        }
                    }
                    catch
                    {
                        // swallow write errors; they will be surfaced elsewhere if fatal
                    }
                }
            }
            catch { }
        }

        // Start listening to a serial port that provides controller commands (e.g. ESP32 Bluepad)
        private void StartControllerSerial(string portName, int baud = 115200)
        {
            try
            {
                StopControllerSerial();
                controllerSerial = new System.IO.Ports.SerialPort(portName, baud);
                controllerSerial.Handshake = System.IO.Ports.Handshake.None;
                controllerSerial.NewLine = "\n";
                controllerSerial.ReadTimeout = 2000;
                controllerSerial.DataReceived += ControllerSerial_DataReceived;
                controllerSerial.Open();
                if (lblCtrlStatus != null && !lblCtrlStatus.IsDisposed)
                {
                    try { lblCtrlStatus.BeginInvoke(new Action(() => lblCtrlStatus.Text = $"ESP Ctrl: Conectado ({portName})")); } catch { }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"No se pudo abrir puerto controller {portName}: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                try { if (controllerSerial != null) controllerSerial.Close(); } catch { }
                controllerSerial = null;
            }
        }

        private void StopControllerSerial()
        {
            if (controllerSerial == null) return;
            try { controllerSerial.DataReceived -= ControllerSerial_DataReceived; } catch { }
            try { if (controllerSerial.IsOpen) controllerSerial.Close(); } catch { }
            controllerSerial = null;
            if (lblCtrlStatus != null && !lblCtrlStatus.IsDisposed)
            {
                try { lblCtrlStatus.BeginInvoke(new Action(() => lblCtrlStatus.Text = "ESP Ctrl: Desconectado")); } catch { }
            }
        }

        private void ControllerSerial_DataReceived(object sender, System.IO.Ports.SerialDataReceivedEventArgs e)
        {
            try
            {
                var sp = sender as System.IO.Ports.SerialPort;
                if (sp == null) return;
                string line = null;
                try { line = sp.ReadLine(); } catch { return; }
                if (string.IsNullOrWhiteSpace(line)) return;
                line = line.Trim();

                // Log raw incoming line to UI safely
                try
                {
                    if (lbActions != null && !lbActions.IsDisposed)
                    {
                        var txt = $"{DateTime.Now:HH:mm:ss.fff} <- {line}";
                        if (lbActions.InvokeRequired) lbActions.BeginInvoke(new Action(() => lbActions.Items.Add(txt)));
                        else lbActions.Items.Add(txt);
                    }
                }
                catch { }

                // Support formats: raw token (FWD), or EXEC:FWD, or other logs containing the token
                var up = line.ToUpperInvariant();
                string token = null;
                if (up.StartsWith("EXEC:")) token = up.Substring(5).Trim();
                else if (up == "FWD" || up == "BWD" || up == "LFT" || up == "RGT" || up == "STP") token = up;
                else
                {
                    // try to find known token after a colon (e.g. "RECV (BT): FWD")
                    var parts = up.Split(new char[] { ':' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 0)
                    {
                        for (int i = parts.Length - 1; i >= 0; i--)
                        {
                            var p = parts[i].Trim();
                            if (p == "FWD" || p == "BWD" || p == "LFT" || p == "RGT" || p == "STP") { token = p; break; }
                        }
                    }
                }

                if (!string.IsNullOrEmpty(token))
                {
                    try { SendLogicalCommand(token); } catch { }
                }
            }
            catch { }
        }

        // Send logical commands exactly as the UI presents them.
        // Any motor wiring compensation belongs in the ESP32 firmware so logs, routes and LCD remain intuitive.
        private void SendLogicalCommand(string logicalCmd)
        {
            SendCommand(logicalCmd);
        }

        private void Init()
        {
            PopulatePorts();
            // Do not use the WinForms timer to poll controller (runs on UI thread). Use background timer.
            try
            {
                controllerPollTimer = new System.Threading.Timer(ControllerPoll, null, 0, 50);
            }
            catch { }
            // start serial writer queue
            serialWriteQueue = new System.Collections.Concurrent.BlockingCollection<string>(new System.Collections.Concurrent.ConcurrentQueue<string>());
            serialWriterCts = new System.Threading.CancellationTokenSource();
            System.Threading.Tasks.Task.Run(() => SerialWriterLoop(serialWriterCts.Token));

            // Initialize global keyboard filter and timer
            try
            {
                keyFilter = new KeyMessageFilter(this);
                Application.AddMessageFilter(keyFilter);

                keyboardTimer = new System.Windows.Forms.Timer();
                keyboardTimer.Interval = 200; // keep-alive every 200 ms
                keyboardTimer.Tick += KeyboardTimer_Tick;
            }
            catch (Exception ex)
            {
                ExceptionHandler.HandleException(ex, false);
            }

            try
            {
                if (pbCanvas != null)
                {
                    pbCanvas.MouseMove += pbCanvas_MouseMove;
                    pbCanvas.MouseLeave += pbCanvas_MouseLeave;
                }
            }
            catch { }
        }

        private void ControllerPoll(object state)
        {
            try
            {
                if (chkUseController == null || !chkUseController.Checked) return;
                var s = XInputWrapper.GetState(0);
                if (s.connected)
                {
                    // Update label on UI thread
                    if (lblCtrlStatus != null && !lblCtrlStatus.IsDisposed)
                    {
                        try { lblCtrlStatus.BeginInvoke(new Action(() => lblCtrlStatus.Text = "Control: Connectado")); } catch { }
                    }
                    // Map dpad to logical commands. These calls are safe from background thread because SendLogicalCommand enqueues writes.
                    if (s.dpadUp) SendLogicalCommand("FWD");
                    else if (s.dpadDown) SendLogicalCommand("BWD");
                    else if (s.dpadLeft) SendLogicalCommand("LFT");
                    else if (s.dpadRight) SendLogicalCommand("RGT");
                    else SendCommand("STP");
                }
                else
                {
                    if (lblCtrlStatus != null && !lblCtrlStatus.IsDisposed)
                    {
                        try { lblCtrlStatus.BeginInvoke(new Action(() => lblCtrlStatus.Text = "Control: No Activo")); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                ExceptionHandler.HandleException(ex, false);
            }
        }

        private void PopulatePorts()
        {
            cbPorts.Items.Clear();
            // Simple port listing - avoid WMI to keep compatibility
            var ports = System.IO.Ports.SerialPort.GetPortNames().ToList();
            ports.Sort();
            foreach (var p in ports) cbPorts.Items.Add(p);
            if (cbPorts.Items.Count > 0) cbPorts.SelectedIndex = 0;
        }

        private void btnRefreshPorts_Click(object sender, EventArgs e)
        {
            PopulatePorts();
        }

        private void btnConnect_Click(object sender, EventArgs e)
        {
            if (serialPort == null || !serialPort.IsOpen)
            {
                if (cbPorts.SelectedItem == null) return;
                var portName = cbPorts.SelectedItem.ToString();
                try
                {
                    serialPort = new System.IO.Ports.SerialPort(portName, 115200);
                    // Prevent indefinite blocking on writes/reads - set sensible timeouts
                    serialPort.Handshake = System.IO.Ports.Handshake.None;
                    serialPort.ReadTimeout = 2000;
                    serialPort.WriteTimeout = 2000;
                    serialPort.ReadBufferSize = 4096;
                    serialPort.WriteBufferSize = 2048;
                    serialPort.Open();
                    btnConnect.Text = "Desconectado";
                    if (lblConnStatus != null) lblConnStatus.Text = $"Status: Conectado ({portName})";
                }
                catch (UnauthorizedAccessException)
                {
                    MessageBox.Show($"Acceso denegado al puerto {portName}. Cierre otras aplicaciones que lo usen y pruebe de nuevo.", "Puerto ocupado", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    serialPort = null;
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"No se pudo abrir {portName}: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    serialPort = null;
                }
            }
            else
            {
                try { serialPort.Close(); } catch { }
                btnConnect.Text = "Conectar";
                if (lblConnStatus != null) lblConnStatus.Text = "Estado: Desconectado";
            }
        }

        private void SendCommand(string cmd)
        {
            // Add to UI log safely (may be null in some edge cases)
            try
            {
                if (lbActions != null && !lbActions.IsDisposed)
                {
                    var text = $"{DateTime.Now:HH:mm:ss.fff} -> {cmd}";
                    if (lbActions.InvokeRequired)
                        lbActions.BeginInvoke(new Action(() => lbActions.Items.Add(text)));
                    else
                        lbActions.Items.Add(text);
                }
            }
            catch
            {
                // ignore logging errors
            }

            if (recording)
            {
                try
                {
                    var delta = (DateTime.Now - lastActionTime).TotalMilliseconds;
                    recordedActions.Add($"{delta}:{cmd}");
                    lastActionTime = DateTime.Now;
                }
                catch { }
            }

            // Enqueue framed command to serial writer thread to avoid blocking UI or threadpool.
            // ESP32 still accepts legacy tokens, but framed packets add sequence and checksum.
            try
            {
                if (serialWriteQueue != null && !serialWriteQueue.IsAddingCompleted)
                {
                    serialWriteQueue.Add(ProtocolMessage.CreateCommand(cmd));
                }
            }
            catch { }

            // Update status label safely (use BeginInvoke to avoid potential deadlocks)
            try
            {
                if (this.lblCurrentCommand != null && !this.lblCurrentCommand.IsDisposed)
                {
                    var status = $"Current: {cmd}";
                    if (this.lblCurrentCommand.InvokeRequired)
                        this.lblCurrentCommand.BeginInvoke(new Action(() => this.lblCurrentCommand.Text = status));
                    else
                        this.lblCurrentCommand.Text = status;
                }
            }
            catch { }
        }
        // Note: original mapping was inverted. Fix mappings so buttons do intuitive actions.
        private void btnForward_MouseDown(object sender, MouseEventArgs e)
        {
            try { SendLogicalCommand("FWD"); }
            catch (Exception ex) { ExceptionHandler.HandleException(ex, false); }
        }
        private void btnBack_MouseDown(object sender, MouseEventArgs e)
        {
            try { SendLogicalCommand("BWD"); }
            catch (Exception ex) { ExceptionHandler.HandleException(ex, false); }
        }
        private void btnLeft_MouseDown(object sender, MouseEventArgs e)
        {
            try { SendLogicalCommand("LFT"); }
            catch (Exception ex) { ExceptionHandler.HandleException(ex, false); }
        }
        private void btnRight_MouseDown(object sender, MouseEventArgs e)
        {
            try { SendLogicalCommand("RGT"); }
            catch (Exception ex) { ExceptionHandler.HandleException(ex, false); }
        }
        private void btnDirection_MouseUp(object sender, MouseEventArgs e)
        {
            try { SendLogicalCommand("STP"); }
            catch (Exception ex) { ExceptionHandler.HandleException(ex, false); }
        }
        private void btnStop_Click(object sender, EventArgs e)
        {
            try { SendLogicalCommand("STP"); }
            catch (Exception ex) { ExceptionHandler.HandleException(ex, false); }
        }

        private void btnStartRecord_Click(object sender, EventArgs e)
        {
            try
            {
                recordedActions.Clear();
                recording = true;
                lastActionTime = DateTime.Now;
                if (lbActions != null && !lbActions.IsDisposed)
                {
                    if (lbActions.InvokeRequired) lbActions.BeginInvoke(new Action(() => lbActions.Items.Add("-- Grabación iniciada --")));
                    else lbActions.Items.Add("-- Grabación iniciada --");
                }
            }
            catch (Exception ex) { ExceptionHandler.HandleException(ex, false); }
        }

        private void btnStopRecord_Click(object sender, EventArgs e)
        {
            try
            {
                recording = false;
                if (lbActions != null && !lbActions.IsDisposed)
                {
                    if (lbActions.InvokeRequired) lbActions.BeginInvoke(new Action(() => lbActions.Items.Add("-- Grabación detenida --")));
                    else lbActions.Items.Add("-- Grabación detenida --");
                }
            }
            catch (Exception ex) { ExceptionHandler.HandleException(ex, false); }
        }

        private async void btnReplay_Click(object sender, EventArgs e)
        {
            try
            {
                if (recordedActions.Count == 0) return;
                replayCts = new System.Threading.CancellationTokenSource();
                foreach (var entry in recordedActions)
                {
                    if (replayCts.IsCancellationRequested) break;
                    var parts = entry.Split(new char[] { ':' }, 2);
                    if (parts.Length != 2) continue;
                    if (!int.TryParse(parts[0], out int ms)) ms = 0;
                    await Task.Delay(ms).ConfigureAwait(true);
                    SendCommand(parts[1]);
                }
            }
            catch (Exception ex) { ExceptionHandler.HandleException(ex, false); }
        }

        private void btnSave_Click(object sender, EventArgs e)
        {
            try
            {
                var ofd = new SaveFileDialog();
                ofd.Filter = "Text Files|*.txt";
                if (ofd.ShowDialog() == DialogResult.OK)
                {
                    System.IO.File.WriteAllLines(ofd.FileName, recordedActions);
                }
            }
            catch (Exception ex) { ExceptionHandler.HandleException(ex, false); }
        }

        private void btnLoad_Click(object sender, EventArgs e)
        {
            try
            {
                var ofd = new OpenFileDialog();
                ofd.Filter = "Text Files|*.txt";
                if (ofd.ShowDialog() == DialogResult.OK)
                {
                    recordedActions = System.IO.File.ReadAllLines(ofd.FileName).ToList();
                    if (lbActions != null && !lbActions.IsDisposed)
                    {
                        if (lbActions.InvokeRequired) lbActions.BeginInvoke(new Action(() => lbActions.Items.Add($"-- Cargadas {recordedActions.Count} acciones --")));
                        else lbActions.Items.Add($"-- Cargadas {recordedActions.Count} acciones --");
                    }
                }
            }
            catch (Exception ex) { ExceptionHandler.HandleException(ex, false); }
        }

        private void controllerTimer_Tick(object sender, EventArgs e)
        {
            try
            {
                if (chkUseController != null && chkUseController.Checked)
                {
                    // Poll XInput controller 0
                    var state = XInputWrapper.GetState(0);
                    if (state.connected)
                    {
                        if (lblCtrlStatus != null)
                        {
                            if (lblCtrlStatus.InvokeRequired) lblCtrlStatus.BeginInvoke(new Action(() => lblCtrlStatus.Text = "Control: Connectado"));
                            else lblCtrlStatus.Text = "Control: Connectado";
                        }
                        // Map DPad
                        if (state.dpadUp) SendLogicalCommand("FWD");
                        else if (state.dpadDown) SendLogicalCommand("BWD");
                        else if (state.dpadLeft) SendLogicalCommand("LFT");
                        else if (state.dpadRight) SendLogicalCommand("RGT");
                        else SendCommand("STP");
                    }
                    else
                    {
                        if (lblCtrlStatus != null)
                        {
                            if (lblCtrlStatus.InvokeRequired) lblCtrlStatus.BeginInvoke(new Action(() => lblCtrlStatus.Text = "Control: No Activo"));
                            else lblCtrlStatus.Text = "Control: No Activo";
                        }
                    }
                }
            }
            catch (Exception ex) { ExceptionHandler.HandleException(ex, false); }
        }

        // Canvas interaction for path drawing
        private void pbCanvas_MouseClick(object sender, MouseEventArgs e)
        {
            try
            {
                // Add point to path
                pathPoints.Add(e.Location);
                previewPoint = null;
                pbCanvas?.Invalidate();
            }
            catch (Exception ex) { ExceptionHandler.HandleException(ex, false); }
        }

        private void pbCanvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (pathPoints.Count == 0) return;
            previewPoint = e.Location;
            pbCanvas?.Invalidate();
        }

        private void pbCanvas_MouseLeave(object sender, EventArgs e)
        {
            previewPoint = null;
            pbCanvas?.Invalidate();
        }

        private void pbCanvas_Paint(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

            var drawingPoints = new List<Point>(pathPoints);
            if (previewPoint.HasValue) drawingPoints.Add(previewPoint.Value);
            var smoothPreview = PathPlanner.BuildPreview(drawingPoints);

            if (pbCanvas != null)
            {
                using (var gridPen = new Pen(Color.FromArgb(225, 225, 225), 1))
                {
                    for (int x = 20; x < pbCanvas.Width; x += 20) g.DrawLine(gridPen, x, 0, x, pbCanvas.Height);
                    for (int y = 20; y < pbCanvas.Height; y += 20) g.DrawLine(gridPen, 0, y, pbCanvas.Width, y);
                }
            }

            if (smoothPreview.Count > 1)
            {
                using (var shadowPen = new Pen(Color.FromArgb(80, 0, 0, 0), 5))
                using (var pen = new Pen(Color.FromArgb(33, 150, 243), 3))
                {
                    g.DrawLines(shadowPen, smoothPreview.ToArray());
                    g.DrawLines(pen, smoothPreview.ToArray());
                }
            }

            foreach (var p in pathPoints)
            {
                g.FillEllipse(Brushes.White, p.X - 5, p.Y - 5, 10, 10);
                g.DrawEllipse(Pens.Red, p.X - 5, p.Y - 5, 10, 10);
            }

            if (previewPoint.HasValue)
            {
                var p = previewPoint.Value;
                using (var brush = new SolidBrush(Color.FromArgb(120, 244, 67, 54)))
                {
                    g.FillEllipse(brush, p.X - 4, p.Y - 4, 8, 8);
                }
            }
        }

        private void btnClearPath_Click(object sender, EventArgs e)
        {
            try
            {
                pathPoints.Clear();
                pbCanvas?.Invalidate();
            }
            catch (Exception ex) { ExceptionHandler.HandleException(ex, false); }
        }

        private void btnPlayPath_Click(object sender, EventArgs e)
        {
            try
            {
                if (pathPoints.Count < 2) return;
                // Disable the button to prevent reentrancy
                if (btnPlayPath != null && !btnPlayPath.IsDisposed)
                {
                    if (btnPlayPath.InvokeRequired) btnPlayPath.BeginInvoke(new Action(() => btnPlayPath.Enabled = false));
                    else btnPlayPath.Enabled = false;
                }

                replayCts = new System.Threading.CancellationTokenSource();
                var token = replayCts.Token;

                // Capture parameters
                var points = pathPoints.ToArray();
                double pixelsPerUnit = (double)nudPixelsPerUnit.Value;
                double unitMultiplier = cbDistanceUnit.SelectedItem != null && cbDistanceUnit.SelectedItem.ToString() == "m" ? 100.0 : 1.0;
                double pixelsPerCentimeter = pixelsPerUnit / unitMultiplier;
                var segments = PathPlanner.BuildSegments(points, pixelsPerCentimeter, 4.0);

                // Run playback on threadpool so UI thread is not involved in awaits/resumes
                System.Threading.Tasks.Task.Run(async () =>
                {
                    try
                    {
                        double remainingCentimeters = segments.Sum(s => s.Centimeters);
                        int segmentNumber = 0;
                        foreach (var segment in segments)
                        {
                            if (token.IsCancellationRequested) break;
                            segmentNumber++;
                            QueueTransportPacket(ProtocolMessage.CreateAutoStatus(segmentNumber, segments.Count, remainingCentimeters));
                            double deltaAngle = NormalizeAngle(segment.AngleDegrees - currentHeadingDeg);
                            await SendRotateAsync(deltaAngle, token).ConfigureAwait(false);
                            currentHeadingDeg = segment.AngleDegrees;
                            await SendMoveDistanceAsync(segment.Centimeters, token).ConfigureAwait(false);
                            remainingCentimeters -= segment.Centimeters;
                        }
                        QueueTransportPacket(ProtocolMessage.CreateCommand("STP"));
                    }
                    catch (Exception ex)
                    {
                        ExceptionHandler.HandleException(ex, false);
                    }
                    finally
                    {
                        // Re-enable button on UI thread
                        if (btnPlayPath != null && !btnPlayPath.IsDisposed)
                        {
                            try
                            {
                                if (btnPlayPath.InvokeRequired) btnPlayPath.BeginInvoke(new Action(() => btnPlayPath.Enabled = true));
                                else btnPlayPath.Enabled = true;
                            }
                            catch { }
                        }
                    }
                });
            }
            catch (Exception ex) { ExceptionHandler.HandleException(ex, false); }
        }

        private static double NormalizeAngle(double angle)
        {
            while (angle > 180) angle -= 360;
            while (angle <= -180) angle += 360;
            return angle;
        }

        private async System.Threading.Tasks.Task SendRotateAsync(double degrees, System.Threading.CancellationToken token)
        {
            if (token.IsCancellationRequested) return;
            // Determine direction
            if (Math.Abs(degrees) < 2.0) return; // small tolerance
            QueueTransportPacket(ProtocolMessage.CreateTurn(degrees, DefaultAutonomousSpeed));
            if (degrees > 0)
            {
                // positive = rotate CCW -> left
                SendLogicalCommand("LFT");
            }
            else
            {
                SendLogicalCommand("RGT");
            }
            var ms = (int)(Math.Abs(degrees) * RotationMsPerDegree);
            try { await System.Threading.Tasks.Task.Delay(ms, token); } catch { }
            SendCommand("STP");
        }

        private async System.Threading.Tasks.Task SendMoveDistanceAsync(double centimeters, System.Threading.CancellationToken token)
        {
            if (token.IsCancellationRequested) return;
            if (centimeters <= 0) return;
            QueueTransportPacket(ProtocolMessage.CreateMove(centimeters, DefaultAutonomousSpeed));
            // Send forward for duration based on assumed speed
            SendLogicalCommand("FWD");
            var seconds = centimeters / ForwardCmPerSecond;
            var ms = (int)(seconds * 1000);
            try { await System.Threading.Tasks.Task.Delay(ms, token).ConfigureAwait(false); } catch { }
            SendLogicalCommand("STP");
        }

        private void QueueTransportPacket(string packet)
        {
            try
            {
                if (serialWriteQueue != null && !serialWriteQueue.IsAddingCompleted)
                {
                    serialWriteQueue.Add(packet);
                }
            }
            catch { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            replayCts?.Cancel();
            // Make sure controller serial is stopped and disposed
            try { StopControllerSerial(); } catch { }
            try { serialWriterCts?.Cancel(); } catch { }
            try { if (serialWriteQueue != null) serialWriteQueue.CompleteAdding(); } catch { }
            if (serialPort != null && serialPort.IsOpen) serialPort.Close();

            // Keyboard control cleanup
            try
            {
                if (keyFilter != null)
                {
                    Application.RemoveMessageFilter(keyFilter);
                }
                if (keyboardTimer != null)
                {
                    keyboardTimer.Stop();
                    keyboardTimer.Dispose();
                }
            }
            catch { }

            base.OnFormClosing(e);
        }

        // Minimal XInput wrapper via P/Invoke
        private static class XInputWrapper
        {
            [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
            private struct XINPUT_STATE { public uint dwPacketNumber; public XINPUT_GAMEPAD Gamepad; }
            [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
            private struct XINPUT_GAMEPAD
            {
                public ushort wButtons; public byte bLeftTrigger; public byte bRightTrigger; public short sThumbLX; public short sThumbLY; public short sThumbRX; public short sThumbRY;
            }

            [System.Runtime.InteropServices.DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
            private static extern uint XInputGetState_1_4(uint dwUserIndex, out XINPUT_STATE pState);
            [System.Runtime.InteropServices.DllImport("xinput1_3.dll", EntryPoint = "XInputGetState")]
            private static extern uint XInputGetState_1_3(uint dwUserIndex, out XINPUT_STATE pState);
            [System.Runtime.InteropServices.DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
            private static extern uint XInputGetState_9_1_0(uint dwUserIndex, out XINPUT_STATE pState);

            public static (bool connected, bool dpadUp, bool dpadDown, bool dpadLeft, bool dpadRight) GetState(int index)
            {
                try
                {
                    XINPUT_STATE state = new XINPUT_STATE();
                    // ensure nested fields are initialized to avoid definite assignment warnings
                    state.Gamepad.wButtons = 0;
                    uint res = 1;
                    // Try available DLLs in order
                    try { res = XInputGetState_1_4((uint)index, out state); }
                    catch (System.DllNotFoundException) { res = 1; }
                    if (res != 0)
                    {
                        try { res = XInputGetState_1_3((uint)index, out state); }
                        catch (System.DllNotFoundException) { res = 1; }
                    }
                    if (res != 0)
                    {
                        try { res = XInputGetState_9_1_0((uint)index, out state); }
                        catch (System.DllNotFoundException) { res = 1; }
                    }

                    if (res != 0) return (false, false, false, false, false);
                    var buttons = state.Gamepad.wButtons;
                    bool up = (buttons & 0x0001) != 0;
                    bool down = (buttons & 0x0002) != 0;
                    bool left = (buttons & 0x0008) != 0;
                    bool right = (buttons & 0x0004) != 0;
                    return (true, up, down, left, right);
                }
                catch { return (false, false, false, false, false); }
            }
        }

        private void lblScale_Click(object sender, EventArgs e)
        {

        }

        private void label1_Click(object sender, EventArgs e)
        {

        }

        private void btnBack_Click(object sender, EventArgs e)
        {

        }

        private void Form1_Load(object sender, EventArgs e)
        {
            // Avoid executing runtime initialization when opened in the Visual Studio designer.
            if (System.ComponentModel.LicenseManager.UsageMode != System.ComponentModel.LicenseUsageMode.Designtime)
            {
                Init();
            }
        }

        private void groupBox5_Enter(object sender, EventArgs e)
        {

        }

        private void btnRight_Click(object sender, EventArgs e)
        {

        }

        // ==========================================
        // KEYBOARD CONTROL AND CONTINUOUS MOVEMENT
        // ==========================================

        public bool HandleKeyDown(Keys key)
        {
            string cmd = MapKeyToCommand(key);
            if (cmd == null) return false;

            lock (activeKeys)
            {
                if (!activeKeys.Contains(cmd))
                {
                    activeKeys.Add(cmd);
                    // Send immediately for zero delay
                    SendLogicalCommand(cmd);

                    // Start keep-alive timer if it is not running
                    if (keyboardTimer != null && !keyboardTimer.Enabled)
                    {
                        keyboardTimer.Start();
                    }
                }
            }
            return true;
        }

        public bool HandleKeyUp(Keys key)
        {
            string cmd = MapKeyToCommand(key);
            if (cmd == null) return false;

            lock (activeKeys)
            {
                if (activeKeys.Contains(cmd))
                {
                    activeKeys.Remove(cmd);

                    if (activeKeys.Count > 0)
                    {
                        // Send the next active key immediately
                        string nextCmd = activeKeys[activeKeys.Count - 1];
                        SendLogicalCommand(nextCmd);
                    }
                    else
                    {
                        // No keys active, stop timer and send stop
                        if (keyboardTimer != null)
                        {
                            keyboardTimer.Stop();
                        }
                        SendLogicalCommand("STP");
                    }
                }
            }
            return true;
        }

        private string MapKeyToCommand(Keys key)
        {
            switch (key)
            {
                case Keys.W:
                case Keys.Up:
                    return "FWD";
                case Keys.S:
                case Keys.Down:
                    return "BWD";
                case Keys.A:
                case Keys.Left:
                    return "LFT";
                case Keys.D:
                case Keys.Right:
                    return "RGT";
                default:
                    return null;
            }
        }

        private void KeyboardTimer_Tick(object sender, EventArgs e)
        {
            lock (activeKeys)
            {
                if (activeKeys.Count > 0)
                {
                    string currentCmd = activeKeys[activeKeys.Count - 1];
                    SendLogicalCommand(currentCmd);
                }
            }
        }

        public class KeyMessageFilter : IMessageFilter
        {
            private readonly Form1 form;
            public KeyMessageFilter(Form1 f) { this.form = f; }

            public bool PreFilterMessage(ref Message m)
            {
                const int WM_KEYDOWN = 0x0100;
                const int WM_KEYUP = 0x0101;
                const int WM_SYSKEYDOWN = 0x0104;
                const int WM_SYSKEYUP = 0x0105;

                // Only intercept keys when this specific form is active/focused
                if (Form.ActiveForm != form) return false;

                if (m.Msg == WM_KEYDOWN || m.Msg == WM_SYSKEYDOWN)
                {
                    Keys key = (Keys)m.WParam.ToInt32();
                    if (form.HandleKeyDown(key))
                        return true; // eat key
                }
                else if (m.Msg == WM_KEYUP || m.Msg == WM_SYSKEYUP)
                {
                    Keys key = (Keys)m.WParam.ToInt32();
                    if (form.HandleKeyUp(key))
                        return true; // eat key
                }
                return false;
            }
        }
    }
}
