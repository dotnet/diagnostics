include(${CLR_SHARED_DIR}/shared.cmake)

if(CLR_CMAKE_HOST_UNIX)
  add_subdirectory(lldbplugin)
endif(CLR_CMAKE_HOST_UNIX)
