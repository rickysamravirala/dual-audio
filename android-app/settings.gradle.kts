pluginManagement {
    repositories {
        google()
        mavenCentral()
        gradlePluginPortal()
    }
}
dependencyResolutionManagement {
    repositoriesMode.set(RepositoriesMode.FAIL_ON_PROJECT_REPOS)
    repositories {
        google()
        mavenCentral()
    }
}
rootProject.name = "DualAudioAndroid"
include(":app")
include(":core:model")
include(":core:device-routing")
include(":core:streaming")
include(":core:audio-engine")
