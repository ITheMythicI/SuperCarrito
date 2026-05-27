// esp32_controller_combined.ino
// Bluepad32 + Bluetooth SPP + USB-Serial forwarding to host Form
// Requiere Bluepad32 (https://github.com/ricrpi/bluepad32) y la librería BluetoothSerial

#define USE_BLUETOOTH // Enable Bluetooth SPP by default

#ifdef USE_BLUETOOTH
// This sketch uses Bluetooth SPP (RFCOMM) to talk wirelessly to a PC.
#include <BluetoothSerial.h>
BluetoothSerial SerialBT;
#endif

#include <Wire.h>
#include <LiquidCrystal_I2C.h>

// LCD I2C 16x2. If the display stays blank, try address 0x3F instead of 0x27.
LiquidCrystal_I2C lcd(0x27, 16, 2);

// fallback LED
#ifndef LED_BUILTIN
  #define LED_PIN 2
#else
  #define LED_PIN LED_BUILTIN
#endif

// pines motores
const int motorA_IN1 = 26;
const int motorA_IN2 = 27;
const int motorB_IN3 = 32;
const int motorB_IN4 = 33;

unsigned long lastSerialCommandMillis = 0;
const unsigned long serialTimeout = 500;
String lastSerialCommand = "STP";
unsigned long lastStatusMillis = 0;
const unsigned long statusInterval = 2000;
String currentCommand = "STP";
int lastPacketSeq = -1;
bool lcdReady = false;
String currentMode = "MANUAL";
String connectionState = "SIN BT";
int autoSegment = 0;
int autoTotalSegments = 0;
float remainingCm = 0.0;
String lcdLine1 = "";
String lcdLine2 = "";
unsigned long lastLcdMillis = 0;
const unsigned long lcdMinInterval = 250;

// No gamepad support on the ESP in this sketch. The PC (Form) handles controller input.

void setup() {
  Serial.begin(115200);

  pinMode(motorA_IN1, OUTPUT); pinMode(motorA_IN2, OUTPUT);
  pinMode(motorB_IN3, OUTPUT); pinMode(motorB_IN4, OUTPUT);
  pinMode(LED_PIN, OUTPUT); digitalWrite(LED_PIN, LOW);
  pararMotores();
  setupLcd();

  // Start SPP (optional remote clients can send commands)
#ifdef USE_BLUETOOTH
  if (!SerialBT.begin("ESP32-Car")) Serial.println("Error BT SPP");
  else Serial.println("Bluetooth SPP iniciado como 'ESP32-Car'");
#else
  Serial.println("Bluetooth SPP disabled (compile with USE_BLUETOOTH)");
#endif

  Serial.println("Envía TEST o FWD/BWD/LFT/RGT/STP por BT o USB-Serial");

  // Init Bluepad32 for gamepad input (optional)
#ifdef USE_BLUEPAD
  Bluepad32.init();
  Bluepad32.onConnect(onGamepadConnected);
  Bluepad32.onDisconnect(onGamepadDisconnected);
#else
  Serial.println("Bluepad32 disabled (compile with USE_BLUEPAD)");
#endif
}

void loop() {
  // status prints (por USB)
  if (millis() - lastStatusMillis > statusInterval) {
    lastStatusMillis = millis();
    Serial.print("BT client: ");
#ifdef USE_BLUETOOTH
    Serial.println(SerialBT.hasClient() ? "YES":"NO");
#else
    Serial.println("N/A");
#endif
    Serial.print("Gamepad: ");
#ifdef USE_BLUEPAD
    Serial.println(gp ? "YES" : "NO");
#else
    Serial.println("N/A");
#endif
    Serial.print("Last cmd: "); Serial.println(lastSerialCommand);
  }

  updateConnectionState();
  updateLcd(false);

  // If Bluepad gamepad present, poll D-Pad and emit commands on change
#ifdef USE_BLUEPAD
  if (gp) {
    int hat = gp->dpad(); // -1 none, 0 up, 1 right, 2 down, 3 left
    String cmd = "";
    if (hat >= 0) {
      if (hat == 0) cmd = "FWD";
      else if (hat == 2) cmd = "BWD";
      else if (hat == 3) cmd = "LFT";
      else if (hat == 1) cmd = "RGT";
      else cmd = "STP";
    } else {
      // if dpad not available, skip to avoid API differences between versions
      cmd = "STP";
    }

    if (cmd.length()) {
      lastSerialCommandMillis = millis();
      lastSerialCommand = cmd;
      // publish raw token first so host Form can receive it
      Serial.println(cmd);
#ifdef USE_BLUETOOTH
      if (SerialBT.hasClient()) SerialBT.println(cmd);
#endif
      // then execute locally
      ejecutarComando(cmd);
    }
    delay(40);
  }
#endif

  // Handle Bluetooth SPP incoming commands (e.g. phone/PC connecting to SPP)
  // Handle Bluetooth SPP incoming commands (if enabled)
#ifdef USE_BLUETOOTH
  if (SerialBT.hasClient() && SerialBT.available()) {
    String cmd = SerialBT.readStringUntil('\n'); cmd.trim();
    if (cmd.length()) {
      String ack;
      bool valid = normalizeIncomingCommand(cmd, ack);
      lastSerialCommandMillis = millis(); lastSerialCommand = cmd;
      Serial.print("RECV (BT): "); Serial.println(cmd);
      if (ack.length()) sendLineBoth(ack);
      if (cmd.equalsIgnoreCase("TEST")) {
        avanzar(); delay(600); pararMotores();
      } else if (valid) {
        // forward raw token to USB-Serial so Form sees it
        Serial.println(cmd);
        ejecutarComando(cmd);
      }
    }
  }
#endif
  // Handle USB-Serial incoming commands (from PC / Form)
  if (Serial.available()) {
    String cmd = Serial.readStringUntil('\n'); cmd.trim();
    if (cmd.length()) {
      lastSerialCommandMillis = millis();
      lastSerialCommand = cmd;
      String ack;
      bool valid = normalizeIncomingCommand(cmd, ack);
      if (ack.length()) sendLineBoth(ack);
      if (valid) ejecutarComando(cmd);
    }
  }

  // LED indicator
  if (millis() - lastSerialCommandMillis < 300) digitalWrite(LED_PIN, HIGH);
  else digitalWrite(LED_PIN, LOW);

  // Safety: stop motors if no commands recently
  if (millis() - lastSerialCommandMillis > serialTimeout && currentCommand != "STP") {
    currentMode = "TIMEOUT";
    ejecutarComando("STP");
  }

  delay(10);
}

void ejecutarComando(String cmd) {
  cmd.trim();
  // normalize to uppercase for direct comparisons
  for (size_t i = 0; i < cmd.length(); ++i) cmd[i] = toupper(cmd[i]);

  if (cmd == currentCommand) return;
  currentCommand = cmd;
  if (cmd == "FWD" || cmd == "BWD" || cmd == "LFT" || cmd == "RGT" || cmd == "STP") {
    if (currentMode != "AUTO" && !(currentMode == "TIMEOUT" && cmd == "STP")) currentMode = "MANUAL";
    updateLcd(true);
  }

  if (cmd == "FWD") {
    // Calibrated for the current wiring: logical forward uses this physical motor pattern.
    girarDerecha();
    Serial.println("EXEC:FWD");
    #ifdef USE_BLUETOOTH
    if (SerialBT.hasClient()) SerialBT.println("EXEC:FWD");
    #endif
  }
  else if (cmd == "BWD") {
    // Logical backward compensation.
    girarIzquierda();
    Serial.println("EXEC:BWD");
    #ifdef USE_BLUETOOTH
    if (SerialBT.hasClient()) SerialBT.println("EXEC:BWD");
    #endif
  }
  else if (cmd == "LFT") {
    // Logical left compensation.
    retroceder();
    Serial.println("EXEC:LFT");
    #ifdef USE_BLUETOOTH
    if (SerialBT.hasClient()) SerialBT.println("EXEC:LFT");
    #endif
  }
  else if (cmd == "RGT") {
    // Logical right compensation.
    avanzar();
    Serial.println("EXEC:RGT");
    #ifdef USE_BLUETOOTH
    if (SerialBT.hasClient()) SerialBT.println("EXEC:RGT");
    #endif
  }
  else if (cmd == "STP") {
    pararMotores();
    Serial.println("EXEC:STP");
    #ifdef USE_BLUETOOTH
    if (SerialBT.hasClient()) SerialBT.println("EXEC:STP");
    #endif
  }
  else if (cmd == "TEST") {
    // convenience test command
    avanzar(); delay(600); pararMotores();
    Serial.println("EXEC:TEST");
    #ifdef USE_BLUETOOTH
    if (SerialBT.hasClient()) SerialBT.println("EXEC:TEST");
    #endif
  } else {
    // unknown: ignore or log
    Serial.print("UNKNOWN CMD: "); Serial.println(cmd);
  }
}

bool normalizeIncomingCommand(String &cmd, String &ack) {
  cmd.trim();
  if (!cmd.startsWith("V1|")) return cmd.length() > 0;

  int p1 = cmd.indexOf('|');
  int p2 = cmd.indexOf('|', p1 + 1);
  int p3 = cmd.indexOf('|', p2 + 1);
  int p4 = cmd.indexOf('|', p3 + 1);
  if (p1 < 0 || p2 < 0 || p3 < 0 || p4 < 0) {
    ack = "ERR|FRAME";
    return false;
  }

  String seqText = cmd.substring(p1 + 1, p2);
  String type = cmd.substring(p2 + 1, p3);
  String payload = cmd.substring(p3 + 1, p4);
  String receivedChecksum = cmd.substring(p4 + 1);
  String body = cmd.substring(0, p4);
  receivedChecksum.trim();

  byte expected = checksumXor(body);
  char checksumText[4];
  snprintf(checksumText, sizeof(checksumText), "%02X", expected);
  if (!receivedChecksum.equalsIgnoreCase(String(checksumText))) {
    ack = "ERR|" + seqText + "|CHK";
    return false;
  }

  int seq = seqText.toInt();
  if (seq == lastPacketSeq) {
    ack = "ACK|" + seqText + "|DUP";
    return false;
  }
  lastPacketSeq = seq;

  if (type == "CMD") {
    cmd = payload;
    ack = "ACK|" + seqText + "|" + cmd;
    if (cmd == "STP" && currentMode == "AUTO") {
      currentMode = "MANUAL";
      autoSegment = 0;
      autoTotalSegments = 0;
      remainingCm = 0;
    }
    return true;
  }

  if (type == "AUTO") {
    parseAutoPayload(payload);
    ack = "ACK|" + seqText + "|AUTO";
    updateLcd(true);
    return false;
  }

  if (type == "MOV") {
    parseMovePayload(payload);
    ack = "ACK|" + seqText + "|MOV";
    updateLcd(true);
    return false;
  }

  if (type == "TRN") {
    parseTurnPayload(payload);
    ack = "ACK|" + seqText + "|TRN";
    updateLcd(true);
    return false;
  }

  ack = "ERR|" + seqText + "|TYPE";
  return false;
}

byte checksumXor(const String &text) {
  byte value = 0;
  for (size_t i = 0; i < text.length(); i++) {
    value ^= (byte)text[i];
  }
  return value;
}

void sendLineBoth(const String &line) {
  Serial.println(line);
#ifdef USE_BLUETOOTH
  if (SerialBT.hasClient()) SerialBT.println(line);
#endif
}

void setupLcd() {
  Wire.begin(21, 22);
  lcd.init();
  lcd.backlight();
  lcdReady = true;
  lcd.clear();
  lcd.setCursor(0, 0);
  lcd.print("ESP32-Car");
  lcd.setCursor(0, 1);
  lcd.print("Iniciando...");
  delay(700);
  updateLcd(true);
}

void updateConnectionState() {
#ifdef USE_BLUETOOTH
  connectionState = SerialBT.hasClient() ? "BT:OK" : "SIN BT";
#else
  connectionState = "USB";
#endif
}

void parseAutoPayload(const String &payload) {
  int c1 = payload.indexOf(',');
  int c2 = payload.indexOf(',', c1 + 1);
  if (c1 < 0 || c2 < 0) return;
  autoSegment = payload.substring(0, c1).toInt();
  autoTotalSegments = payload.substring(c1 + 1, c2).toInt();
  remainingCm = payload.substring(c2 + 1).toFloat();
  currentMode = "AUTO";
}

void parseMovePayload(const String &payload) {
  int comma = payload.indexOf(',');
  String distanceText = comma >= 0 ? payload.substring(0, comma) : payload;
  if (autoTotalSegments == 0) remainingCm = distanceText.toFloat();
  currentMode = "AUTO";
}

void parseTurnPayload(const String &payload) {
  currentMode = "AUTO";
}

void updateLcd(bool force) {
  if (!lcdReady) return;
  if (!force && millis() - lastLcdMillis < lcdMinInterval) return;
  lastLcdMillis = millis();

  String line1;
  String line2;

  if (currentMode == "AUTO") {
    line1 = "AUTO ";
    if (autoTotalSegments > 0) {
      line1 += "SEG:";
      line1 += autoSegment;
      line1 += "/";
      line1 += autoTotalSegments;
    } else {
      line1 += connectionState;
    }
    line2 = "REST:";
    line2 += String((int)remainingCm);
    line2 += "cm ";
    line2 += currentCommand;
  } else if (currentMode == "TIMEOUT") {
    line1 = "TIMEOUT ";
    line1 += connectionState;
    line2 = "CMD:STP SEGURO";
  } else {
    line1 = "MANUAL ";
    line1 += connectionState;
    line2 = "CMD:";
    line2 += currentCommand;
  }

  line1 = fitLcdLine(line1);
  line2 = fitLcdLine(line2);
  if (!force && line1 == lcdLine1 && line2 == lcdLine2) return;

  lcdLine1 = line1;
  lcdLine2 = line2;
  lcd.setCursor(0, 0);
  lcd.print(line1);
  lcd.setCursor(0, 1);
  lcd.print(line2);
}

String fitLcdLine(String text) {
  if (text.length() > 16) return text.substring(0, 16);
  while (text.length() < 16) text += " ";
  return text;
}

void avanzar(){ digitalWrite(motorA_IN1,HIGH); digitalWrite(motorA_IN2,LOW); digitalWrite(motorB_IN3,HIGH); digitalWrite(motorB_IN4,LOW); }
void retroceder(){ digitalWrite(motorA_IN1,LOW); digitalWrite(motorA_IN2,HIGH); digitalWrite(motorB_IN3,LOW); digitalWrite(motorB_IN4,HIGH); }
void girarIzquierda(){ digitalWrite(motorA_IN1,HIGH); digitalWrite(motorA_IN2,LOW); digitalWrite(motorB_IN3,LOW); digitalWrite(motorB_IN4,HIGH); }
void girarDerecha(){ digitalWrite(motorA_IN1,LOW); digitalWrite(motorA_IN2,HIGH); digitalWrite(motorB_IN3,HIGH); digitalWrite(motorB_IN4,LOW); }
void pararMotores(){ digitalWrite(motorA_IN1,LOW); digitalWrite(motorA_IN2,LOW); digitalWrite(motorB_IN3,LOW); digitalWrite(motorB_IN4,LOW); }
