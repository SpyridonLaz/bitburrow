use std::{env, path::PathBuf, process::Command};

fn main() {
    println!("cargo:rerun-if-changed=src/bitburrow.ico");
    println!("cargo:rerun-if-env-changed=BITBURROW_RC");
    if let Some(rc) = env::var_os("BITBURROW_RC") {
        let out = PathBuf::from(env::var_os("OUT_DIR").unwrap());
        let file = out.join("desktop.rc");
        let res = out.join("desktop.res");
        std::fs::write(&file, "1 ICON \"src/bitburrow.ico\"\r\n").unwrap();
        assert!(
            Command::new(rc)
                .args(["/nologo", "/fo"])
                .arg(&res)
                .arg(&file)
                .status()
                .unwrap()
                .success()
        );
        println!("cargo:rustc-link-arg={}", res.display());
    }
}
