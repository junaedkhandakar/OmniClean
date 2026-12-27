fn main() {
    println!("cargo:rerun-if-changed=../../app.ico");
    println!("cargo:rerun-if-changed=../../app.manifest");
    println!("cargo:rerun-if-changed=../../targets.json");
    println!("cargo:rerun-if-changed=../../debloat.json");
    println!("cargo:rerun-if-changed=../../regfiles");

    #[cfg(target_os = "windows")]
    {
        let mut res = winres::WindowsResource::new();
        res.set_icon("../../app.ico");
        res.set_manifest_file("../../app.manifest");
        res.set("ProductName", "OmniClean Universal Windows Performance & Storage Suite");
        res.set("FileDescription", "OmniClean — Windows Storage Optimizer & System Utility");
        res.set("CompanyName", "Junaed Khandakar");
        res.set("LegalCopyright", "Copyright 2026 Junaed Khandakar");
        if let Err(e) = res.compile() {
            println!("cargo:warning=Failed to compile Windows resources: {e}");
        }
    }
}
