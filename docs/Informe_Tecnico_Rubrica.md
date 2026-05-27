# Informe tecnico para nivel Excelente 90-100

Proyecto: auto electrico con ESP32, Bluetooth, interfaz C# y modo autonomo.

## Arquitectura objetivo

```mermaid
flowchart LR
  UI["Interfaz C# WinForms"] --> Planner["PathPlanner: suavizado y segmentos"]
  UI --> Protocol["ProtocolMessage: secuencia + checksum"]
  Protocol --> BT["Bluetooth SPP / COM"]
  BT --> ESP["ESP32"]
  ESP --> Motor["Drivers L298N"]
  Motor --> Wheels["Motores DC"]
  ESP --> LCD["LCD: modo, conexion, segmento, distancia"]
  ESP --> Sensors["Futuro: encoders, ultrasonico, IMU"]
```

## Flujo de comunicacion recomendado

```mermaid
sequenceDiagram
  participant C as C# App
  participant B as Bluetooth COM
  participant E as ESP32
  participant M as Motores
  C->>B: V1|seq|CMD|FWD|checksum
  B->>E: trama
  E->>E: validar version, checksum, duplicado
  E-->>C: ACK|seq|FWD
  E->>M: ejecutar comando
  E-->>C: EXEC:FWD
```

Formato actual implementado:

`V1|secuencia|CMD|comando|checksum`

Ejemplo:

`V1|12|CMD|FWD|5A`

El ESP32 tambien acepta los comandos legacy `FWD`, `BWD`, `LFT`, `RGT`, `STP` para pruebas por monitor serial.

## Prioridades de mejora

| Area | Problema detectado | Impacto rubrica | Solucion concreta | Impacto | Dificultad |
|---|---|---|---|---|---|
| Electronica | L298N y motores pueden meter ruido al ESP32 | Fallos en demostracion, perdida BT, reinicios | Alimentacion separada para logica/motores, GND comun, capacitor 470-1000 uF cerca del L298N y 100 nF por motor | Alto | Baja |
| Control motor | Movimiento todo/nada sin PWM | Baja precision en curvas/distancias | Usar pines ENA/ENB con PWM LEDC del ESP32, velocidad por comando | Alto | Media |
| Bluetooth | Comandos sin validacion | Perdidas invisibles o comandos corruptos | Protocolo con `seq`, `ACK`, `ERR`, checksum XOR | Alto | Baja |
| Autonomo | Ruta por segmentos rectos y tiempos estimados | Desviacion acumulada | Suavizado Catmull-Rom, remuestreo por distancia, calibracion cm/s y ms/grado | Alto | Media |
| C# | Logica concentrada en Form1 | Mantenibilidad baja | Separar protocolo, planeacion de ruta, transporte serial, UI | Alto | Media |
| LCD | Sin maquina de estados visible | Baja claridad durante exposicion | Estados: MANUAL, AUTO, CONECTADO, SEGMENTO, RESTANTE, ERROR | Medio | Baja |
| Documentacion | Faltan diagramas replicables | Pierde puntos aunque funcione | Mantener este informe, conexion fisica, protocolo y manual de usuario | Alto | Baja |

## Hardware y electronica

Problema: los motores DC generan picos de corriente y ruido electromagnetico. Con el ESP32 y L298N en protoboard, los falsos contactos y caidas de voltaje suelen aparecer justo durante la demostracion.

Por que afecta la rubrica: un proyecto excelente debe ser estable, reproducible y bien integrado, no solo funcional en condiciones ideales.

Solucion inmediata:

- Separar alimentacion de motores y logica. Usar bateria de motores hacia `+12V/Vs` del L298N y regulador estable de 5 V/3.3 V para ESP32 si no se alimenta por USB.
- Unir tierras: `GND bateria`, `GND L298N`, `GND ESP32`.
- Colocar capacitor electrolitico de 470 uF a 1000 uF en entrada del L298N.
- Agregar capacitores ceramicos de 100 nF en bornes de cada motor.
- Fijar cables de motores con borneras, cinchos o soldadura. Evitar cables Dupont flojos en corriente de motor.
- Separar fisicamente cables de motor de cables de senal del ESP32.

Mejora futura:

- Reemplazar L298N por TB6612FNG o DRV8833 para menor perdida de energia y mejor eficiencia.
- Agregar encoders de rueda para control cerrado de distancia.
- Agregar fusible o interruptor general accesible.

## ESP32 + L298N

Conexion sugerida:

| Funcion | ESP32 | L298N |
|---|---:|---|
| Motor A IN1 | GPIO 26 | IN1 |
| Motor A IN2 | GPIO 27 | IN2 |
| Motor B IN3 | GPIO 32 | IN3 |
| Motor B IN4 | GPIO 33 | IN4 |
| Motor A PWM | GPIO 25 | ENA |
| Motor B PWM | GPIO 14 | ENB |
| Tierra comun | GND | GND |

Nota de calibracion actual:

- La app C# envia comandos logicos: `FWD`, `BWD`, `LFT`, `RGT`, `STP`.
- El LCD y el log muestran esos mismos comandos logicos.
- La compensacion por cableado/orientacion de motores se realiza dentro del firmware ESP32, en `ejecutarComando`.
- Si en el futuro se corrige el cableado fisico, solo se debe ajustar esa tabla de ejecucion en el sketch.

Ejemplo recomendado para PWM en ESP32:

```cpp
const int ENA = 25;
const int ENB = 14;
const int PWM_FREQ = 20000;
const int PWM_RES = 8;

void setupPwm() {
  ledcSetup(0, PWM_FREQ, PWM_RES);
  ledcSetup(1, PWM_FREQ, PWM_RES);
  ledcAttachPin(ENA, 0);
  ledcAttachPin(ENB, 1);
}

void setSpeed(int left, int right) {
  ledcWrite(0, constrain(left, 0, 255));
  ledcWrite(1, constrain(right, 0, 255));
}
```

## Bluetooth

Problema: sin confirmacion de recepcion, la app no sabe si el ESP32 recibio el comando. Esto provoca incertidumbre en modo autonomo.

Solucion implementada:

- La app C# ya genera tramas con version, secuencia y checksum.
- El ESP32 valida tramas, responde `ACK|seq|cmd` o `ERR|seq|motivo`.
- El ESP32 conserva compatibilidad con comandos simples.

Mejora futura:

- En C#, leer respuestas `ACK/ERR` con `DataReceived`.
- Reintentar hasta 2 veces si no llega `ACK` en 150-250 ms.
- Mostrar indicador visual: conectado, esperando ACK, error, reconectando.

## Interfaz C#

Problema: `Form1.cs` tenia demasiadas responsabilidades: UI, serial, control, grabacion, dibujo y reproduccion.

Solucion implementada:

- `ProtocolMessage.cs`: encapsula formato de tramas.
- `PathPlanner.cs`: encapsula suavizado y segmentos de trayectoria.
- `Form1.cs`: usa suavizado visual y previsualizacion al mover el mouse.

Mejoras recomendadas siguientes:

- Crear `SerialTransport.cs` para abrir/cerrar puerto, enviar cola, recibir ACK y reconectar.
- Crear `RouteRecorder.cs` para grabar/reproducir acciones.
- Crear `RobotController.cs` para convertir acciones logicas en comandos fisicos.

Patrones apropiados:

- State Machine para modos `Disconnected`, `Manual`, `Autonomous`, `Error`.
- Command Pattern para `FWD`, `BWD`, `LFT`, `RGT`, `STP`.
- Repository simple para guardar/cargar rutas.

## Modo autonomo

Problema: la precision por tiempo depende de bateria, friccion, peso y superficie. La desviacion se acumula en cada giro.

Solucion inmediata:

- Calibrar `ForwardCmPerSecond` con una prueba de 100 cm.
- Calibrar `RotationMsPerDegree` con giros de 90 y 180 grados.
- Usar la ruta suavizada en C# para evitar giros bruscos.
- Dividir ruta en segmentos cortos de 4 cm para transiciones suaves.

Mejora futura:

- Agregar encoders y control PID de velocidad por rueda.
- Agregar IMU para corregir angulo.
- Agregar comando `MOV,cm,speed` y `TRN,deg,speed` ejecutados directamente en firmware con reporte de avance.

## LCD

Estados recomendados:

```mermaid
stateDiagram-v2
  [*] --> Desconectado
  Desconectado --> Manual: BT conectado
  Manual --> Autonomo: iniciar ruta
  Autonomo --> Manual: ruta terminada
  Manual --> Error: timeout/error
  Autonomo --> Error: timeout/error
  Error --> Manual: reconexion/reset
```

Pantallas sugeridas:

- Manual: `MANUAL BT:OK` / `CMD:FWD V:180`
- Autonomo: `AUTO SEG 03/18` / `REST: 42 cm`
- Conexion: `BT:OK ACK:12` / `BAT:7.4V`
- Error: `ERR: CHECKSUM` / `REINTENTANDO`

Regla anti-parpadeo: actualizar LCD solo si cambio el texto o cada 250 ms maximo.

Implementacion actual:

- El sketch inicializa un LCD I2C 16x2 en direccion `0x27`.
- Usa `SDA = GPIO 21` y `SCL = GPIO 22`.
- Muestra `MANUAL`, `AUTO` o `TIMEOUT`.
- Muestra estado Bluetooth, comando actual, segmento actual y distancia restante estimada.
- Si el LCD no muestra texto, probar direccion `0x3F` en el constructor `LiquidCrystal_I2C`.

## Manual de usuario breve

1. Encender bateria de motores y ESP32.
2. Verificar que el LED del ESP32 indique actividad.
3. Emparejar Bluetooth con `ESP32-Car`.
4. Abrir la app C# y seleccionar el puerto COM del Bluetooth.
5. Presionar `Conectar`.
6. Probar `Adelante`, `Atras`, `Izq`, `Der`, `Frenar`.
7. Dibujar una ruta en el canvas.
8. Ajustar escala `pixeles/unidad`.
9. Presionar reproducir ruta.
10. Detener con `Frenar` si el auto se desvia.

## Riesgos de demostracion y mitigacion

| Riesgo | Sintoma | Mitigacion |
|---|---|---|
| Bateria baja | Auto gira mas lento o no avanza recto | Cargar bateria, llevar repuesto, medir voltaje antes |
| Puerto COM ocupado | App no conecta | Cerrar monitor serial/Arduino IDE |
| Cables flojos | Un motor no responde | Etiquetar cables, usar borneras, prueba previa de cada rueda |
| Ruido motor | ESP32 se reinicia | Capacitores, tierras firmes, alimentacion separada |
| Ruta imprecisa | Termina desplazado | Calibrar velocidad/giros en la misma superficie |
| Bluetooth saturado | Comandos tardios | Enviar solo cambios de estado y mantener `STP` de seguridad |

## Checklist final para nivel Excelente

- [ ] Diagrama de conexion impreso o en diapositiva.
- [ ] Protocolo explicado con ejemplo real.
- [ ] Video corto de respaldo por si falla el entorno.
- [ ] Ruta autonoma simple y repetible preparada.
- [ ] Bateria cargada y cables fijados.
- [ ] Prueba manual antes de modo autonomo.
- [ ] Explicar limitaciones y mejoras futuras: encoders, PID, IMU, driver eficiente.
- [ ] Mostrar el codigo modular: `ProtocolMessage`, `PathPlanner`, sketch ESP32.
