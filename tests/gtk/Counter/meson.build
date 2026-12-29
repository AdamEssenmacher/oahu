project('oahu-counter', 'c', 'vala', meson_version: '>=1.1')

# Only valac's generated C needs these exceptions. Keep the Vala checks strict.
add_project_arguments(meson.get_compiler('c').get_supported_arguments(
    '-Wno-unused-variable', '-Wno-unused-but-set-variable', '-Wno-discarded-qualifiers'), language: 'c')
add_project_arguments('--fatal-warnings', language: 'vala')

gtk = [dependency('gtk4'), dependency('libadwaita-1', version: '>=1.4')]
screen = files('window.vala', 'checks.vala')
runtime = meson.current_source_dir() / '../../../src/gtk/OahuGtk'
generated = configure_file(input: get_option('models') / 'CounterViewModel.vala',
    output: 'CounterViewModel.vala', copy: true)

executable('native-counter', screen, 'native.vala', dependencies: gtk)
shared_library('oahu-gtk', screen, 'screens.vala', generated, runtime / 'model.vala',
    runtime / 'wire.vala', dependencies: gtk)
executable('wire-integers', 'integers.vala', runtime / 'wire.vala',
    dependencies: dependency('json-glib-1.0'))
