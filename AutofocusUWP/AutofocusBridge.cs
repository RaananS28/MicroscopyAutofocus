using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

class AutofocusBridge {
    static int Main(string[] args) {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string packagesDir = Path.Combine(localAppData, "Packages");
        string localStateDir = null;

        if (Directory.Exists(packagesDir)) {
            foreach (var dir in Directory.GetDirectories(packagesDir, "MicroscopyAutofocusUWP_*")) {
                string candidate = Path.Combine(dir, "LocalState");
                if (Directory.Exists(candidate)) {
                    localStateDir = candidate;
                    break;
                }
            }
        }

        if (localStateDir == null) {
            localStateDir = Path.Combine(Path.GetTempPath(), "MicroscopyAutofocusJob");
            Directory.CreateDirectory(localStateDir);
        }

        string requestFile = Path.Combine(localStateDir, "job_request.txt");
        string statusFile = Path.Combine(localStateDir, "job_status.txt");
        string doneFile = Path.Combine(localStateDir, "job_done.txt");
        string logFile = Path.Combine(localStateDir, "job_log.txt");

        try {
            if (!File.Exists(requestFile)) {
                File.WriteAllText(statusFile, "ERROR: No job_request.txt found in " + localStateDir);
                File.WriteAllText(doneFile, "1");
                return 1;
            }

            string[] lines = File.ReadAllLines(requestFile);
            if (lines.Length < 3) {
                File.WriteAllText(statusFile, "ERROR: Malformed job_request.txt");
                File.WriteAllText(doneFile, "1");
                return 1;
            }

            string exePath = lines[0].Trim();
            string arguments = lines[1].Trim();
            string workingDir = lines[2].Trim();

            File.WriteAllText(statusFile, "RUNNING: " + exePath + " " + arguments);

            var psi = new ProcessStartInfo(exePath, arguments) {
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using (var process = new Process()) {
                process.StartInfo = psi;
                var stdout = new StringBuilder();
                var stderr = new StringBuilder();

                process.OutputDataReceived += (s, e) => {
                    if (e.Data != null) {
                        stdout.AppendLine(e.Data);
                        try {
                            if (!string.IsNullOrWhiteSpace(e.Data))
                                File.WriteAllText(statusFile, e.Data.Trim());
                        } catch { }
                    }
                };

                process.ErrorDataReceived += (s, e) => {
                    if (e.Data != null) {
                        stderr.AppendLine(e.Data);
                    }
                };

                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                process.WaitForExit();

                File.WriteAllText(logFile, "=== STDOUT ===\r\n" + stdout.ToString() + "\r\n=== STDERR ===\r\n" + stderr.ToString());

                if (process.ExitCode == 0) {
                    File.WriteAllText(statusFile, "SUCCESS");
                    File.WriteAllText(doneFile, "0");
                    return 0;
                } else {
                    string errMsg = "FAILED: ExitCode " + process.ExitCode + "\r\n" + (stderr.Length > 0 ? stderr.ToString() : stdout.ToString());
                    File.WriteAllText(statusFile, errMsg);
                    File.WriteAllText(doneFile, process.ExitCode.ToString());
                    return process.ExitCode;
                }
            }
        } catch (Exception ex) {
            File.WriteAllText(statusFile, "EXCEPTION: " + ex.ToString());
            File.WriteAllText(doneFile, "-1");
            return -1;
        }
    }
}
