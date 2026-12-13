fn main() {
    println!("cargo:rerun-if-changed=assets/UniLex.ico");
    if std::env::var_os("CARGO_CFG_WINDOWS").is_some() {
        let mut res = winresource::WindowsResource::new();
        res.set_icon("assets/UniLex.ico");
        res.set("ProductName", "UniLex");
        res.set("FileDescription", "UniLex - Unity Game Localization Tool");
        res.compile().expect("Failed to compile Windows icon resource");
    }
}
