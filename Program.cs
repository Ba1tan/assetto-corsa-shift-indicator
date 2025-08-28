using System;
using System.IO.Ports;
using System.Linq;
using System.Threading;
using AssettoCorsaSharedMemory;

namespace ACGearIndicator
{
    class Program
    {
        static SerialPort? arduinoPort;
        static AssettoCorsa? ac;
        static int lastGear = -99;
        static int lastRpmPercent = 0;
        static bool isConnected = false;
        static int maxRpm = 8000; // Default, will be updated from car data
        static bool shiftLightActive = false;

        // Configuration
        const int SHIFT_LIGHT_THRESHOLD = 95; // Start blinking at 95% of max RPM
        const int YELLOW_ZONE = 85;           // Yellow zone starts at 85%
        const int UPDATE_RATE_MS = 50;        // 20 Hz update rate

        static void Main(string[] args)
        {
            Console.WriteLine("=================================");
            Console.WriteLine(" Assetto Corsa Gear Indicator");
            Console.WriteLine(" with RPM Shift Light v2.0");
            Console.WriteLine("=================================\n");

            if (!ConnectToArduino())
            {
                Console.WriteLine("\nPress any key to exit...");
                Console.ReadKey();
                return;
            }

            SetupAssettoCorsa();

            Console.WriteLine("\nControls:");
            Console.WriteLine("  ESC - Exit");
            Console.WriteLine("  R - Reset connection");
            Console.WriteLine("  T - Test shift light");
            Console.WriteLine("\n");

            while (true)
            {
                if (Console.KeyAvailable)
                {
                    var key = Console.ReadKey(true);
                    if (key.Key == ConsoleKey.Escape)
                        break;
                    else if (key.Key == ConsoleKey.R)
                    {
                        Console.WriteLine("\nResetting connection...");
                        ResetConnection();
                    }
                    else if (key.Key == ConsoleKey.T)
                    {
                        Console.WriteLine("\nTesting shift light...");
                        TestShiftLight();
                    }
                }
                Thread.Sleep(100);
            }

 
            Cleanup();
        }

        static bool ConnectToArduino()
        {
            Console.WriteLine("Searching for Arduino...");

            // List all COM ports
            string[] ports = SerialPort.GetPortNames();

            if (ports.Length == 0)
            {
                Console.WriteLine("ERROR: No COM ports found!");
                return false;
            }

            Console.WriteLine("\nAvailable COM ports:");
            for (int i = 0; i < ports.Length; i++)
            {
                Console.WriteLine($"  [{i}] {ports[i]}");
            }

            // Try auto-detection first
            string? selectedPort = null;
            foreach (string port in ports)
            {
                try
                {
                    using (var testPort = new SerialPort(port, 9600))
                    {
                        testPort.ReadTimeout = 1000;
                        testPort.Open();
                        Thread.Sleep(2000); // Wait for Arduino reset

                        // Send test command
                        testPort.WriteLine("TEST");
                        Thread.Sleep(100);

                        if (testPort.BytesToRead > 0)
                        {
                            string response = testPort.ReadExisting();
                            if (response.Contains("OK"))
                            {
                                selectedPort = port;
                                Console.WriteLine($"\n✓ Auto-detected Arduino on {port}");
                                break;
                            }
                        }
                    }
                }
                catch { }
            }

            // Manual selection
            if (selectedPort == null)
            {
                Console.Write("\nAuto-detection failed. Enter port number from list above: ");
                if (int.TryParse(Console.ReadLine(), out int portIndex) &&
                    portIndex >= 0 && portIndex < ports.Length)
                {
                    selectedPort = ports[portIndex];
                }
                else
                {
                    Console.WriteLine("ERROR: Invalid port selection!");
                    return false;
                }
            }

            // Connect
            try
            {
                arduinoPort = new SerialPort(selectedPort, 9600);
                arduinoPort.DataBits = 8;
                arduinoPort.Parity = Parity.None;
                arduinoPort.StopBits = StopBits.One;
                arduinoPort.Handshake = Handshake.None;
                arduinoPort.ReadTimeout = 500;
                arduinoPort.WriteTimeout = 500;

                arduinoPort.Open();
                Thread.Sleep(2000); // Wait for Arduino to reset

                Console.WriteLine($"✓ Connected to Arduino on {selectedPort}");

                //initial data
                SendDataToArduino(0, 0, 0); // Neutral, 0 RPM

                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"ERROR: Failed to connect to Arduino: {ex.Message}");
                return false;
            }
        }

        static void SetupAssettoCorsa()
        {
            Console.WriteLine("\nConnecting to Assetto Corsa...");

            ac = new AssettoCorsa();

            // Set update intervals
            ac.PhysicsInterval = UPDATE_RATE_MS;   // 20 Hz for physics
            ac.GraphicsInterval = 1000;   // 1 Hz for graphics
            ac.StaticInfoInterval = 5000; // Static info

            // events
            ac.PhysicsUpdated += OnPhysicsUpdated;
            ac.StaticInfoUpdated += OnStaticInfoUpdated;
            ac.GameStatusChanged += OnGameStatusChanged;

            // Start the connection
            ac.Start();

            Console.WriteLine("Waiting for Assetto Corsa...");
            Console.WriteLine("Please start the game and enter a driving session.\n");
        }

        static void OnPhysicsUpdated(object sender, PhysicsEventArgs e)
        {
            if (!isConnected) return;

            // Get data
            int rawGear = e.Physics.Gear;
            int currentGear = rawGear - 1;  // Fix AC offset: 0=R, 1=N, 2=1st, etc.
            int currentRpm = e.Physics.Rpms;
            float speed = e.Physics.SpeedKmh;

            
            int rpmPercent = maxRpm > 0 ? (currentRpm * 100 / maxRpm) : 0;

           
            bool shouldBlink = rpmPercent >= SHIFT_LIGHT_THRESHOLD;

            // if something changed or in shift zone
            if (currentGear != lastGear ||
                Math.Abs(rpmPercent - lastRpmPercent) > 2 ||
                shouldBlink || shiftLightActive)
            {
                lastGear = currentGear;
                lastRpmPercent = rpmPercent;
                shiftLightActive = shouldBlink;

                // Display on console with visual RPM bar
                string gearDisplay = GetGearDisplay(currentGear);
                string rpmBar = CreateRpmBar(rpmPercent);

                Console.Write($"\rGear: {gearDisplay} | RPM: {currentRpm,5}/{maxRpm} | {rpmBar} | Speed: {speed,6:F1} km/h");

                if (shouldBlink)
                {
                    Console.Write(" [SHIFT!]");
                }

                Console.Write("     ");

                //Send to Arduino
                SendDataToArduino(currentGear, currentRpm, rpmPercent);
            }
        }

        static void OnStaticInfoUpdated(object sender, StaticInfoEventArgs e)
        {
            if (!isConnected)
            {
                isConnected = true;

                // Update max RPM from car data
                maxRpm = e.StaticInfo.MaxRpm;

                Console.WriteLine("\n✓ Connected to Assetto Corsa!");
                Console.WriteLine($"  Car: {e.StaticInfo.CarModel}");
                Console.WriteLine($"  Track: {e.StaticInfo.Track}");
                Console.WriteLine($"  Driver: {e.StaticInfo.PlayerName} {e.StaticInfo.PlayerSurname}");
                Console.WriteLine($"  Max RPM: {maxRpm}");
                Console.WriteLine($"  Shift Light: {SHIFT_LIGHT_THRESHOLD}% ({maxRpm * SHIFT_LIGHT_THRESHOLD / 100} RPM)");
                Console.WriteLine("\n=================================");
                Console.WriteLine("Data streaming to Arduino...\n");

                // Send max RPM to Arduino
                SendConfigToArduino();
            }
        }

        static void OnGameStatusChanged(object sender, GameStatusEventArgs e)
        {
            string statusName = AssettoCorsa.StatusNameLookup.ContainsKey(e.GameStatus)
                ? AssettoCorsa.StatusNameLookup[e.GameStatus]
                : e.GameStatus.ToString();

            Console.WriteLine($"\n>>> Game Status: {statusName} <<<\n");

            if (e.GameStatus == AC_STATUS.AC_OFF)
            {
                isConnected = false;
                shiftLightActive = false;
                Console.WriteLine("Game disconnected. Waiting for reconnection...");

                // Reset Arduino display
                SendDataToArduino(0, 0, 0);
            }
        }

        static string GetGearDisplay(int gear)
        {
            switch (gear)
            {
                case -1: return "R";  
                case 0: return "N"; 
                default: return gear.ToString();
            }
        }

        static string CreateRpmBar(int rpmPercent)
        {
            int barLength = 20;
            int filledLength = (rpmPercent * barLength) / 100;

            string bar = "[";
            for (int i = 0; i < barLength; i++)
            {
                if (i < filledLength)
                {
                    if (rpmPercent >= SHIFT_LIGHT_THRESHOLD)
                        bar += "!";
                    else if (rpmPercent >= YELLOW_ZONE)
                        bar += "=";
                    else
                        bar += "-";
                }
                else
                {
                    bar += " ";
                }
            }
            bar += "]";

            return bar + $" {rpmPercent,3}%";
        }

        static void SendDataToArduino(int gear, int rpm, int rpmPercent)
        {
            if (arduinoPort == null || !arduinoPort.IsOpen)
                return;

            try
            {
                // Convert gear: -1 (R) = 10, 0 (N) = 0, 1-7 = 1-7
                int gearValue = gear == -1 ? 10 : gear;

                // Send format: "G:gear,R:rpm,P:percent"
                // Ex "G:3,R:5500,P:75"
                string message = $"G:{gearValue},R:{rpm},P:{rpmPercent}";

                arduinoPort.WriteLine(message);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"\nERROR sending to Arduino: {ex.Message}");
            }
        }

        static void SendConfigToArduino()
        {
            if (arduinoPort == null || !arduinoPort.IsOpen)
                return;

            try
            {
                string message = $"CONFIG,{maxRpm},{SHIFT_LIGHT_THRESHOLD}";
                arduinoPort.WriteLine(message);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"\nERROR sending config to Arduino: {ex.Message}");
            }
        }

        static void TestShiftLight()
        {
            if (arduinoPort == null || !arduinoPort.IsOpen)
            {
                Console.WriteLine("Arduino not connected!");
                return;
            }

            // Send test sequence
            for (int i = 0; i <= 100; i += 5)
            {
                SendDataToArduino(3, (maxRpm * i) / 100, i); // Show gear 3 with increasing RPM
                Thread.Sleep(100);
            }

            // Blink at max RPM
            for (int i = 0; i < 10; i++)
            {
                SendDataToArduino(3, maxRpm, 100);
                Thread.Sleep(200);
            }

            // Return to standart
            SendDataToArduino(0, 0, 0);
        }

        static void ResetConnection()
        {
            if (ac != null)
            {
                ac.Stop();
                Thread.Sleep(500);
                ac.Start();
            }

            if (arduinoPort != null && arduinoPort.IsOpen)
            {
                SendDataToArduino(0, 0, 0);
            }
        }

        static void Cleanup()
        {
            Console.WriteLine("\nShutting down...");

            // Stop AC connection
            if (ac != null)
            {
                ac.Stop();
            }

            // Close Arduino connection
            if (arduinoPort != null && arduinoPort.IsOpen)
            {
                SendDataToArduino(0, 0, 0); 
                Thread.Sleep(100);
                arduinoPort.Close();
                arduinoPort.Dispose();
            }

            Console.WriteLine("Cleanup complete.");
        }
    }
}