// Ambient weather for the header: temperature and humidity where the Mac is.
//  Location: Core Location if the user allows it (macOS asks once), otherwise the approximate location of the
//            internet connection (IP geolocation, ipwho.is). Coordinates are rounded to ~1 km before being sent.
//  Place name: Apple's CLGeocoder (device location) or the IP service.
//  Weather:  Open-Meteo (open source, free, no API key): the model grid point closest to that location.
// Location refreshes hourly, weather every 15 minutes.
import Foundation
import CoreLocation

struct WeatherInfo {
    var tempC = 0.0, feelsLikeC = 0.0, humidity = 0.0
    var code = 0
    var isDay = true
    var place: String?
    var region: String?
    var locationSource = ""
    var updated = Date.distantPast
    var error: String?

    var symbol: String {   // SF Symbol for the WMO weather code
        switch code {
        case 0, 1: return isDay ? "sun.max" : "moon.stars"
        case 2: return isDay ? "cloud.sun" : "cloud.moon"
        case 3: return "cloud"
        case 45, 48: return "cloud.fog"
        case 51...57: return "cloud.drizzle"
        case 61...67, 80...82: return "cloud.rain"
        case 71...77, 85, 86: return "snowflake"
        case 95...99: return "cloud.bolt.rain"
        default: return "cloud"
        }
    }
    var description: String {
        switch code {
        case 0: return "Clear"
        case 1: return "Mainly clear"
        case 2: return "Partly cloudy"
        case 3: return "Overcast"
        case 45, 48: return "Fog"
        case 51...57: return "Drizzle"
        case 61...67: return "Rain"
        case 71...77: return "Snow"
        case 80...82: return "Rain showers"
        case 85, 86: return "Snow showers"
        case 95...99: return "Thunderstorm"
        default: return "Cloudy"
        }
    }
}

final class WeatherService: NSObject, ObservableObject, CLLocationManagerDelegate {
    @Published private(set) var info: WeatherInfo?

    private let manager = CLLocationManager()
    private var lat: Double?, lon: Double?
    private var place: String?, region: String?, source = ""
    private var locAt = Date.distantPast, weatherAt = Date.distantPast
    private var timer: Timer?
    private var waitingForDevice = false

    /// off: no location or weather requests at all (the app then makes no network connections). Saved; on a first
    /// launch it stays off until the welcome box has asked.
    @Published var enabled: Bool = UserDefaults.standard.bool(forKey: "setupDone")
        ? (UserDefaults.standard.object(forKey: "weatherEnabled") as? Bool ?? true) : false {
        didSet {
            if enabled { tick() } else { info = nil; lat = nil; lon = nil; locAt = .distantPast; weatherAt = .distantPast }
        }
    }

    override init() {
        super.init()
        manager.delegate = self
        manager.desiredAccuracy = kCLLocationAccuracyKilometer
        timer = Timer.scheduledTimer(withTimeInterval: 60, repeats: true) { [weak self] _ in self?.tick() }
        DispatchQueue.main.asyncAfter(deadline: .now() + 1) { [weak self] in self?.tick() }
    }

    func refreshNow() { guard enabled else { return }; locAt = .distantPast; weatherAt = .distantPast; tick() }

    private func tick() {
        guard enabled else { return }
        let now = Date()
        if lat == nil || now.timeIntervalSince(locAt) >= 3600 { locate() }
        if lat != nil && now.timeIntervalSince(weatherAt) >= 900 { fetchWeather() }
    }

    // MARK: location
    private func locate() {
        guard !waitingForDevice else { return }
        let status = manager.authorizationStatus
        if CLLocationManager.locationServicesEnabled() && status != .denied && status != .restricted {
            waitingForDevice = true
            if status == .notDetermined { manager.requestWhenInUseAuthorization() }
            manager.requestLocation()
            // if Core Location doesn't answer (permission prompt ignored, no Wi-Fi), use the IP location
            DispatchQueue.main.asyncAfter(deadline: .now() + 15) { [weak self] in
                guard let self = self, self.waitingForDevice else { return }
                self.waitingForDevice = false
                self.locateByIP()
            }
        } else {
            locateByIP()
        }
    }

    func locationManager(_ manager: CLLocationManager, didUpdateLocations locations: [CLLocation]) {
        guard let loc = locations.last else { return }
        waitingForDevice = false
        CLGeocoder().reverseGeocodeLocation(loc) { [weak self] marks, _ in
            let m = marks?.first
            DispatchQueue.main.async {
                self?.setLocation(loc.coordinate.latitude, loc.coordinate.longitude,
                                  place: m?.locality ?? m?.subAdministrativeArea,
                                  region: [m?.administrativeArea, m?.isoCountryCode].compactMap { $0 }.joined(separator: ", "),
                                  source: "device location")
            }
        }
    }

    func locationManager(_ manager: CLLocationManager, didFailWithError error: Error) {
        guard waitingForDevice else { return }
        waitingForDevice = false
        locateByIP()
    }

    func locationManagerDidChangeAuthorization(_ manager: CLLocationManager) {
        if manager.authorizationStatus == .authorizedAlways { manager.requestLocation() }
    }

    private func locateByIP() {
        get("https://ipwho.is/?fields=success,city,region,country_code,latitude,longitude") { [weak self] json in
            guard let self = self else { return }
            guard let j = json, (j["success"] as? Bool) == true,
                  let la = (j["latitude"] as? NSNumber)?.doubleValue, let lo = (j["longitude"] as? NSNumber)?.doubleValue else {
                self.setError("location unavailable"); return
            }
            self.setLocation(la, lo, place: j["city"] as? String,
                             region: [j["region"] as? String, j["country_code"] as? String].compactMap { $0 }.joined(separator: ", "),
                             source: "IP location (approximate)")
        }
    }

    private func setLocation(_ la: Double, _ lo: Double, place: String?, region: String?, source: String) {
        lat = la; lon = lo; self.place = (place?.isEmpty ?? true) ? nil : place; self.region = region; self.source = source
        locAt = Date(); weatherAt = .distantPast
        fetchWeather()
    }

    // MARK: weather
    private func fetchWeather() {
        guard let la = lat, let lo = lon else { return }
        let url = String(format: "https://api.open-meteo.com/v1/forecast?latitude=%.2f&longitude=%.2f", la, lo) +   // ~1 km
            "&current=temperature_2m,relative_humidity_2m,apparent_temperature,weather_code,is_day&timezone=auto"
        get(url) { [weak self] json in
            guard let self = self else { return }
            guard let c = json?["current"] as? [String: Any],
                  let t = (c["temperature_2m"] as? NSNumber)?.doubleValue,
                  let h = (c["relative_humidity_2m"] as? NSNumber)?.doubleValue else { self.setError("weather unavailable"); return }
            var w = WeatherInfo()
            w.tempC = t; w.humidity = h
            w.feelsLikeC = (c["apparent_temperature"] as? NSNumber)?.doubleValue ?? t
            w.code = (c["weather_code"] as? NSNumber)?.intValue ?? 3
            w.isDay = ((c["is_day"] as? NSNumber)?.intValue ?? 1) == 1
            w.place = self.place; w.region = self.region; w.locationSource = self.source; w.updated = Date()
            if self.enabled { self.info = w }   // switched off meanwhile: drop it
            self.weatherAt = Date()
        }
    }

    private func setError(_ msg: String) {
        guard enabled else { return }
        if var w = info { w.error = msg; info = w } else { var w = WeatherInfo(); w.error = msg; info = w }
    }

    private func get(_ url: String, _ done: @escaping ([String: Any]?) -> Void) {
        guard let u = URL(string: url) else { done(nil); return }
        var req = URLRequest(url: u, timeoutInterval: 15)
        req.setValue("LaptopWidget/1.0", forHTTPHeaderField: "User-Agent")
        URLSession.shared.dataTask(with: req) { data, _, _ in
            let json = data.flatMap { try? JSONSerialization.jsonObject(with: $0) as? [String: Any] }
            DispatchQueue.main.async { done(json) }
        }.resume()
    }
}
