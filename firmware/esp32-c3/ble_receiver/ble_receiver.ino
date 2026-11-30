#include <BLEDevice.h>
#include <GxEPD2_3C.h>
#include <SPI.h>
#include <atomic>

constexpr uint8_t kBootPin = 9;
#if !CONFIG_IDF_TARGET_ESP32C3
#error Select ESP32C3 Dev Module
#endif
constexpr char serviceId[] = "47b10000-1711-4aa0-aabb-001122334455";
constexpr char frameId[] = "47b10001-1711-4aa0-aabb-001122334455";
constexpr size_t planeBytes = 400 * 300 / 8;

uint8_t frame[2 * planeBytes];
size_t received;
bool receiving;
std::atomic<uint8_t> status{0};
std::atomic<uint32_t> windowEnd{0};
BLEServer* bleServer = nullptr;


GxEPD2_3C<GxEPD2_420c_GDEY042Z98, 32> display(GxEPD2_420c_GDEY042Z98(7, 3, 4, 1));



class Connections : public BLEServerCallbacks {
  void onConnect(BLEServer*, ble_gap_conn_desc*) override {

    windowEnd = 0;
    Serial.println("BLE client connected.");
  }
  void onDisconnect(BLEServer*) override {
    receiving = false;
    Serial.println("BLE client disconnected; advertising.");
    BLEDevice::startAdvertising();
  }
};

class Frames : public BLECharacteristicCallbacks {
  void onRead(BLECharacteristic* c) override {
    uint8_t value = status.load();
    c->setValue(&value, 1);
  }
  void onWrite(BLECharacteristic* c) override {
    auto p = c->getData();
    auto n = c->getLength();
    if (status == 3) return;
    if (n == 1 && p[0] == 1) {
      received = 0;
      receiving = true;
      status = 0;
    } else if (receiving && n > 1 && p[0] == 2 && n - 1 <= sizeof(frame) - received) {
      memcpy(frame + received, p + 1, n - 1);
      received += n - 1;
    } else {
      bool complete = receiving && n == 1 && p[0] == 3 && received == sizeof(frame);
      receiving = false;
      status = complete ? 3 : 2;
    }
  }
};

void setup() {
  Serial.begin(115200);
  pinMode(kBootPin, INPUT_PULLUP);


  SPI.begin(5, -1, 6, 7);
  display.init(115200);
  display.setRotation(0);
  display.epd2.selectFastFullUpdate(false);

  BLEDevice::init("EInkMonitor");
  bleServer = BLEDevice::createServer();
  bleServer->setCallbacks(new Connections());
  auto service = bleServer->createService(serviceId);
  auto c = service->createCharacteristic(
      frameId,
      BLECharacteristic::PROPERTY_WRITE | BLECharacteristic::PROPERTY_READ);
  c->setCallbacks(new Frames());
  service->start();

  auto adv = BLEDevice::getAdvertising();
  adv->addServiceUUID(serviceId);
  adv->setScanResponse(true);
  adv->start();
  Serial.println("EInkMonitor BLE v1.5.2-c3 ready. Advertising; hold BOOT 1.5s to reset BLE.");
}

void loop() {
  static uint32_t pressed = 0;
  static bool triggered = false;



  const uint32_t now = millis();

  if (digitalRead(kBootPin) == HIGH) {
    pressed = 0;
    triggered = false;
  } else if (!pressed) {
    pressed = now ? now : 1;
  } else if (!triggered && now - pressed >= 1500) {
    if (bleServer && bleServer->getConnectedCount() > 0) {
      bleServer->disconnect(bleServer->getConnId());
    }
    receiving = false;
    status = 0;
    windowEnd = now + 120000;

    BLEDevice::startAdvertising();
    triggered = true;

    Serial.println("BLE reset: disconnected old client and started advertising (120s).");
  }

  if (windowEnd && int32_t(windowEnd.load() - now) <= 0) windowEnd = 0;

  if (status == 3) {
    Serial.println("Refreshing e-ink display...");
    display.setFullWindow();
    display.firstPage();
    do {
      display.fillScreen(GxEPD_WHITE);
      display.drawBitmap(0, 0, frame, 400, 300, GxEPD_BLACK);
      display.drawBitmap(0, 0, frame + planeBytes, 400, 300, GxEPD_RED);
    } while (display.nextPage());
    display.hibernate();
    status = 1;
    Serial.println("Display refresh done.");
  }
  delay(10);
}
